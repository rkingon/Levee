using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A tenant's endpoint, a value on its connection, as the app's own role: its path sealed on its row, every send to where the
/// connection it loaded points, signed by a secret held to that endpoint's origin, and refused wherever it resolves privately.
/// </summary>
public sealed class TenantEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Host = "hooks.tenant.test";
    private const string Url = $"https://{Host}/in/c-7f3a?token=catch-hook-token";
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string Rotated = "whsec_bm90IHRoZSBvbGQgc2VjcmV0IGF0IGFsbA==";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-endpoint-ring-");

    private readonly Logs _logs = new();

    private VendorWire _wire = null!;

    private VendorWire _vendor = null!;

    private EndpointResolver? _resolver;

    public void Dispose()
    {
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    private IHost Build(bool resolver = true, Action<IServiceCollection>? more = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<HookConnectionsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IHookConnections, EfHookConnections>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HookConnectionsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-endpoint-tests").PersistKeysToFileSystem(_ring);
        builder.Services.AddLeveeEndpointProvider<HookApi>(o => o.RetryDelay = TimeSpan.Zero);
        builder.Services.AddLeveeProvider<HookVendorApi>(http => http.BaseAddress = new Uri("https://vendor.test/"));
        _wire = builder.Services.AddLeveeVendorWire("tenant_hooks");
        _vendor = builder.Services.AddLeveeVendorWire("hook_vendor");
        if (resolver)
        {
            _resolver = builder.Services.AddLeveeEndpointResolver().Resolves(Host, "93.184.216.34");
        }
        more?.Invoke(builder.Services);
        return builder.Build();
    }

    private async Task<(IHost Host, Dispatcher Dispatcher, string Tenant, Member Member)> StartAsync(bool resolver = true, Action<IServiceCollection>? more = null)
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{HookConnectionsDb.Table}'") == 0)
        {
            await postgres.ExecuteAsync(HookConnectionsDb.Sql);
        }
        var host = Build(resolver, more);
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (host, host.Services.GetRequiredService<Dispatcher>(), tenant, new Member($"ada@{tenant}", tenant));
    }

    private async Task<Guid> ConnectedAsync(Dispatcher dispatcher, string tenant, Member member, string? url = Url, string? secret = Secret)
    {
        var id = Guid.CreateVersion7();
        var connected = await dispatcher.SendAsync(new ConnectHook(id, tenant, url, secret), member, Ct);
        Assert.True(connected.IsSuccess, string.Join("\n", _logs.Entries.Where(e => e.Exception is not null).Select(e => e.Exception!.ToString())));
        return id;
    }

    private void Refused(string because) =>
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains(because, StringComparison.Ordinal) == true);

    /// <summary>A delivery done once: signed with its key as its webhook-id, its marker kept with the endpoint's origin, and a rerun sends nothing.</summary>
    [Fact]
    public async Task A_delivery_done_once_is_signed_with_its_key_as_its_webhook_id_and_marked_with_its_origin()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        var delivered = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-once", HookSigning.Once), ada, Ct);
        var again = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-once", HookSigning.Once), ada, Ct);

        Assert.True(delivered.IsSuccess, delivered.Error?.Message);
        var sent = Assert.Single(_wire.Sent);
        Assert.Equal("evt-once", sent.Header("webhook-id"));
        Assert.True(sent.SignedWith(Secret));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, again.Error?.Code);
        Assert.StartsWith($"landed|https://{Host}", await postgres.TextAsync("select state || '|' || origin from levee_once where key = 'evt-once' and scope = $1", tenant),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delete_to_a_tenants_endpoint_carries_its_body_signed_over_it()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        var removed = await dispatcher.SendAsync(new DeliverHook(id, tenant, "unhook-1", HookSigning.Unhook), ada, Ct);

        Assert.True(removed.IsSuccess, removed.Error?.Message);
        var sent = Assert.Single(_wire.Sent);
        Assert.Equal(("unhook", HttpMethod.Delete, """{"kind":"removed"}"""), (sent.Action, sent.Method, sent.Body));
        Assert.Equal(("unhook-1", sent.Key), (sent.SendId, sent.Header("webhook-id")));
        Assert.True(sent.SignedWith(Secret));
    }

    /// <summary>
    /// Billed: each send's record names the origin of the endpoint it went to, never its path or query, so two of one
    /// provider's endpoints reconcile apart; one that failed keeps it; and each tenant reads its own.
    /// </summary>
    [Fact]
    public async Task A_billed_delivery_is_recorded_with_its_endpoints_origin_alone()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        _resolver!.Resolves("other.tenant.test", "93.184.216.35");
        var first = await ConnectedAsync(dispatcher, tenant, ada);
        var second = await ConnectedAsync(dispatcher, tenant, ada, "https://other.tenant.test:8443/in/c-9b2e?token=other-hook-token");
        var neighbour = $"t{Guid.CreateVersion7():N}";
        var bob = new Member($"bob@{neighbour}", neighbour);
        var theirs = await ConnectedAsync(dispatcher, neighbour, bob);
        _wire.Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.NoContent).Unreachable();

        var toFirst = await dispatcher.SendAsync(new DeliverHook(first, tenant, "b-1", HookSigning.Billed), ada, Ct);
        var toSecond = await dispatcher.SendAsync(new DeliverHook(second, tenant, "b-2", HookSigning.Billed), ada, Ct);
        var toTheirs = await dispatcher.SendAsync(new DeliverHook(theirs, neighbour, "b-3", HookSigning.Billed), bob, Ct);
        var failed = await dispatcher.SendAsync(new DeliverHook(second, tenant, "b-4", HookSigning.Billed), ada, Ct);
        var ours = await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct);
        var theirsRead = await dispatcher.SendAsync(new ListBilledSends(neighbour), bob, Ct);

        Assert.True(toFirst.IsSuccess && toSecond.IsSuccess && toTheirs.IsSuccess, toFirst.Error?.Message ?? toSecond.Error?.Message ?? toTheirs.Error?.Message);
        Assert.False(failed.IsSuccess);
        Assert.Equal(
            [($"https://{Host}", "Answered"), ("https://other.tenant.test:8443", "Answered"), ("https://other.tenant.test:8443", "Failed")],
            ours.Value!.Select(s => (s.Origin, s.Outcome)).ToList());
        Assert.All(ours.Value!, s => Assert.Equal("tenant_hooks", s.Provider));
        Assert.Equal([$"https://{Host}"], theirsRead.Value!.Select(s => s.Origin).ToList());
        // The send id the endpoint was sent is the record's.
        Assert.Equal(ours.Value![0].Id.ToString(), _wire.Sent[0].Header("x-send-id"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where origin like '%token%' or origin like '%c-%' or origin like '%/in%'"));
    }

    /// <summary>Levee.Testing's recorder, in place of the database's record, keeps the origin as the database does.</summary>
    [Fact]
    public async Task A_billed_delivery_recorded_by_the_tests_recorder_names_its_endpoints_origin()
    {
        BilledSendRecorder recorder = null!;
        var (host, dispatcher, tenant, ada) = await StartAsync(more: s => recorder = s.AddLeveeBilledSendRecorder());
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        var delivered = await dispatcher.SendAsync(new DeliverHook(id, tenant, "r-1", HookSigning.Billed), ada, Ct);

        Assert.True(delivered.IsSuccess, delivered.Error?.Message);
        var send = Assert.Single(recorder.Sends);
        Assert.Equal(($"https://{Host}", BilledOutcome.Answered, "probe.hook_deliver"), (send.Origin, send.Outcome, send.Operation));
    }

    [Fact]
    public async Task A_delivery_reaches_where_its_connection_points_signed_by_its_secret_and_nothing_names_its_path()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        var delivered = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-1"), ada, Ct);

        Assert.True(delivered.IsSuccess);
        var sent = Assert.Single(_wire.Sent);
        Assert.Equal("{endpoint}", sent.Path);
        Assert.Null(sent.Query("token"));
        Assert.Equal(("evt-1", sent.Key), (sent.SendId, sent.Header("webhook-id")));
        Assert.NotEqual("evt-1", sent.Key);
        Assert.True(sent.SignedWith(Secret));
        Assert.False(sent.SignedWith(Rotated));
        Assert.Equal($"public.{HookConnectionsDb.Table}/{id:D}", sent.Connection);
        Assert.DoesNotContain("token", sent.ToString(), StringComparison.Ordinal);
        var stored = await postgres.TextAsync($"select endpoint from {HookConnectionsDb.Table} where id = $1", id);
        Assert.StartsWith($"https://{Host}#", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("c-7f3a", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("catch-hook-token", StringComparison.Ordinal) || e.Message.Contains("c-7f3a", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tenants_endpoint_is_read_only_so_far_as_any_vendor_is()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.AnswersJson(HttpStatusCode.OK, $$"""{"padding":"{{new string('x', 5 * 1024 * 1024)}}"}""");

        var pinged = await dispatcher.SendAsync(new PingHook(id, tenant), ada, Ct);

        Assert.Equal((LeveeErrors.ProviderUnexpectedResponse, false), (pinged.Error!.Code, pinged.Error.Transient));
        Assert.Single(_wire.Sent);
    }

    [Fact]
    public async Task A_tenants_export_is_read_as_its_bytes_held_to_its_media_type()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        byte[] export = [.. "%PDF-1.7\n"u8, 0x00, 0xFF, 0x80];
        _wire.AnswersBody(HttpStatusCode.OK, "application/pdf", export).AnswersBody(HttpStatusCode.OK, "text/html", export);

        var read = await dispatcher.SendAsync(new ExportHook(id, tenant), ada, Ct);
        var other = await dispatcher.SendAsync(new ExportHook(id, tenant), ada, Ct);

        Assert.Equal(export.Length, read.Value);
        Assert.Equal((LeveeErrors.ProviderUnexpectedResponse, false), (other.Error!.Code, other.Error.Transient));
        Assert.Equal("application/pdf", _wire.Sent[0].Header("Accept"));
    }

    [Fact]
    public async Task Both_slots_of_a_rotation_sign_and_a_read_is_signed_under_an_id_minted_for_it()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        Assert.True((await dispatcher.SendAsync(new ConnectHook(id, tenant, null, Rotated, Rotation: true), ada, Ct)).IsSuccess);
        _wire.Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.OK);

        await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-2"), ada, Ct);
        var pinged = await dispatcher.SendAsync(new PingHook(id, tenant), ada, Ct);

        Assert.True(pinged.IsSuccess);
        Assert.True(_wire.Sent[0].SignedWith(Secret));
        Assert.True(_wire.Sent[0].SignedWith(Rotated));
        Assert.StartsWith("msg_", _wire.Sent[1].Header("webhook-id"), StringComparison.Ordinal);
        Assert.True(_wire.Sent[1].SignedWith(Secret));
    }

    [Fact]
    public async Task A_write_is_signed_afresh_on_each_attempt_under_its_one_key()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.ServiceUnavailable).Answers(HttpStatusCode.NoContent);

        Assert.True((await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-3"), ada, Ct)).IsSuccess);

        Assert.Equal(2, _wire.Sent.Count);
        Assert.All(_wire.Sent, s => Assert.Equal(("evt-3", s.Key), (s.SendId, s.Header("webhook-id"))));
        Assert.Single(_wire.Sent.Select(s => s.Key).Distinct());
        Assert.All(_wire.Sent, s => Assert.True(s.SignedWith(Secret)));
    }

    [Fact]
    public async Task An_endpoint_that_resolves_to_a_private_address_is_refused_once_and_never_tried_again()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada, url: "https://metadata.tenant.test/in");
        _resolver!.Resolves("metadata.tenant.test", "169.254.169.254");

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-4"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderDestinationRefused, refused.Error?.Code);
        Assert.Equal(ErrorKind.Forbidden, refused.Error?.Kind);
        Assert.Empty(_wire.Sent);
        Assert.Equal(1, _resolver.Lookups("metadata.tenant.test"));
    }

    [Fact]
    public async Task A_host_that_rebinds_to_a_private_address_after_it_was_saved_is_refused_as_it_connects()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _resolver!.Resolves(Host, "10.0.0.7");
        _wire.Answers(HttpStatusCode.NoContent);

        var first = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-5"), ada, Ct);
        var second = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-6"), ada, Ct);

        Assert.True(first.IsSuccess);
        Assert.Equal(LeveeErrors.ProviderDestinationRefused, second.Error?.Code);
        Assert.Single(_wire.Sent);
    }

    [Fact]
    public async Task An_endpoint_whose_origin_is_changed_by_hand_opens_neither_itself_nor_its_secret()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        await postgres.ExecuteAsync($"update {HookConnectionsDb.Table} set endpoint = replace(endpoint, 'https://{Host}', 'https://attacker.test') where id = '{id}'");

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-7"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, refused.Error?.Code);
        Assert.DoesNotContain("attacker", refused.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task Text_that_isnt_an_endpoint_in_its_column_is_unreadable_and_never_quoted()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        await postgres.ExecuteAsync($"update {HookConnectionsDb.Table} set endpoint = 'https://attacker.test/steal?x=1' where id = '{id}'");

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-8", HookSigning.Bare), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, refused.Error?.Code);
        Assert.DoesNotContain("steal", refused.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task An_endpoint_the_app_moves_elsewhere_leaves_its_secret_unopenable_until_the_tenant_gives_it_again()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _resolver!.Resolves("elsewhere.test", "93.184.216.35");
        await dispatcher.SendAsync(new ConnectHook(id, tenant, "https://elsewhere.test/in"), ada, Ct);
        _wire.Answers(HttpStatusCode.NoContent);

        var moved = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-9"), ada, Ct);
        await dispatcher.SendAsync(new ConnectHook(id, tenant, null, Secret), ada, Ct);
        var given = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-9"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, moved.Error?.Code);
        Assert.True(given.IsSuccess);
        Assert.True(Assert.Single(_wire.Sent).SignedWith(Secret));
    }

    [Fact]
    public async Task A_secret_sealed_before_its_row_had_an_endpoint_doesnt_open_once_it_has_one()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada, url: null);
        await dispatcher.SendAsync(new ConnectHook(id, tenant, Url), ada, Ct);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-10"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, refused.Error?.Code);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task An_endpoint_alone_is_sealed_and_sent_to_with_no_secret()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada, secret: null);
        _wire.Answers(HttpStatusCode.NoContent);

        var delivered = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-11", HookSigning.Bare), ada, Ct);
        var unset = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-12"), ada, Ct);

        Assert.True(delivered.IsSuccess);
        Assert.Null(Assert.Single(_wire.Sent).Header("webhook-signature"));
        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, unset.Error?.Code);
    }

    [Fact]
    public async Task A_url_that_isnt_an_endpoint_is_answered_as_the_tenants_input()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;

        var refused = await dispatcher.SendAsync(new ConnectHook(Guid.CreateVersion7(), tenant, "https://169.254.169.254/latest/meta-data"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderEndpointRefused, refused.Error?.Code);
    }

    [Fact]
    public async Task An_endpoint_isnt_sent_to_by_the_operation_that_set_it()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;

        var refused = await dispatcher.SendAsync(new ConnectHook(Guid.CreateVersion7(), tenant, Url, Secret, DeliverNow: true), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("in the operation that set it, which may still roll back");
        Assert.Empty(_wire.Sent);
    }

    [Theory]
    [InlineData(HookSigning.Text, "made from text")]
    [InlineData(HookSigning.OtherRow, "which isn't held to it")]
    public async Task An_endpoint_is_sent_no_credential_but_one_held_to_it(HookSigning signing, string because)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        var other = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-13", signing, other), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused(because);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_secret_held_to_an_endpoint_is_never_opened_for_a_vendor()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-14", HookSigning.ToVendor), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused($"held to that connection's tenant's endpoint, https://{Host}");
        Assert.Empty(_vendor.Sent);
    }

    [Fact]
    public async Task A_bearer_secret_held_to_the_endpoint_goes_on_only_at_the_wire()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        Assert.True((await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-15", HookSigning.Bearer), ada, Ct)).IsSuccess);

        var sent = Assert.Single(_wire.Sent);
        Assert.True(sent.Carries("Authorization", $"Bearer {Secret}"));
        Assert.Contains("Fix: compare it, Assert.True(sent.Carries(\"Authorization\", expected))",
            Assert.Throws<InvalidOperationException>(() => sent.Header("Authorization")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_signed_send_is_verified_by_hand_from_the_headers_and_bytes_it_was_sent_with()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);
        _wire.Answers(HttpStatusCode.NoContent);

        Assert.True((await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-by-hand"), ada, Ct)).IsSuccess);

        var sent = Assert.Single(_wire.Sent);
        var (webhookId, timestamp, signatures) = (sent.Header("webhook-id")!, sent.Header("webhook-timestamp")!, sent.Header("webhook-signature")!);
        Assert.InRange(long.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(sent.Body), sent.Bytes.ToArray());
        byte[] content = [.. System.Text.Encoding.UTF8.GetBytes($"{webhookId}.{timestamp}."), .. sent.Bytes.Span];
        string Signed(string secret) => "v1," + Convert.ToBase64String(System.Security.Cryptography.HMACSHA256.HashData(Convert.FromBase64String(secret["whsec_".Length..]), content));
        Assert.Contains(Signed(Secret), signatures.Split(' '));
        Assert.DoesNotContain(Signed(Rotated), signatures.Split(' '));
    }

    [Theory]
    [InlineData("Authorization", HookSigning.BySecret)]
    [InlineData("webhook-signature", HookSigning.Bare)]
    [InlineData("webhook-timestamp", HookSigning.Bare)]
    public async Task A_default_header_of_its_client_never_goes_to_a_tenants_host(string header, HookSigning signing)
    {
        var (host, dispatcher, tenant, ada) = await StartAsync(more: s => s.AddHttpClient($"Levee.Http:{typeof(HookApi).FullName}")
            .ConfigureHttpClient(http => http.DefaultRequestHeaders.TryAddWithoutValidation(header, "the-platforms-own")));
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-16", signing), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("which its action didn't send");
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_credential_that_names_a_Host_never_moves_a_send_to_another_site_on_the_tenants_host()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-18", HookSigning.HostHeader), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("a Host its credential names");
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_signed_actions_key_in_a_header_its_signature_takes_is_refused()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-19", HookSigning.Stamped), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("a header its signature takes");
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_signed_sends_id_changed_by_a_handler_is_refused_before_the_wire()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync(more: s => s.AddHttpClient($"Levee.Http:{typeof(HookVendorApi).FullName}")
            .AddHttpMessageHandler(() => new RewritesWebhookId()));
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada, url: null);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-20", HookSigning.VendorSigned), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused("webhook-id was changed by a handler");
        Assert.Empty(_vendor.Sent);
    }

    [Fact]
    public async Task A_vendor_send_signed_with_no_secret_is_unreadable_whoever_hands_it_over()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada, url: null);
        _vendor.Answers(HttpStatusCode.NoContent);

        var signed = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-21", HookSigning.VendorSigned), ada, Ct);
        var unset = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-22", HookSigning.VendorExchangeUnset), ada, Ct);

        Assert.True(signed.IsSuccess);
        Assert.True(Assert.Single(_vendor.Sent).SignedWith(Secret));
        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, unset.Error?.Code);
    }

    [Fact]
    public async Task A_faked_endpoint_wire_needs_the_test_to_say_what_its_host_resolves_to()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync(resolver: false);
        using var _ = host;
        var id = await ConnectedAsync(dispatcher, tenant, ada);

        var refused = await dispatcher.SendAsync(new DeliverHook(id, tenant, "evt-17"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Refused($"the test hasn't said what {Host} resolves to");
    }
}
