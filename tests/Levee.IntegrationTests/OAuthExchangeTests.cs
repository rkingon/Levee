using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A member's consent exchanged and its grant sent with, refreshed and let go across two nodes over one database and one key
/// ring, as the app's own role: a code exchanged once, a refresh made once and never sent again past the wire, a 401's retry
/// under the consent the call read or none, and a grant whose row was replaced or removed sent with by no node.
/// </summary>
public sealed class OAuthExchangeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");

    private readonly Logs _logs = new();

    private readonly SharedWire _api = new((_, _) => Task.FromResult(SharedWire.Json(HttpStatusCode.OK, """{"count":3}""")));

    private readonly SharedWire _tokens = new((_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1")));

    public void Dispose()
    {
        _api.Dispose();
        _tokens.Dispose();
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    private IHost Build(bool store = true, RecordingLedger? ledger = null, TimeSpan? total = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<DriveLinksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IDriveLinks, EfDriveLinks>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        if (store)
        {
            builder.Services.AddLeveePostgres<DriveLinksDb>();
            builder.Services.AddLeveeOxbow(postgres.JobsSource);
            if (ledger is not null)
            {
                builder.Services.AddSingleton<IOAuthGrantLedger>(ledger);
            }
        }
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-exchange-tests").PersistKeysToFileSystem(_ring);
        builder.Services.AddSingleton(new LinkDriveSettings(new Uri("https://auth.drive.test/oauth/token")));
        builder.Services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("link_drive_authorization_code"), _tokens);
        builder.Services.AddLeveeProvider<LinkDriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o =>
            {
                o.RetryDelay = TimeSpan.Zero;
                if (total is { } bound)
                {
                    (o.TotalTimeout, o.AttemptTimeout) = (bound, bound);
                }
            })
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<LinkDriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, "app", "s3cret", new Uri("https://app.test/callback")));
        builder.Services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("link_photos_authorization_code"), _tokens);
        builder.Services.AddLeveeProvider<LinkPhotosApi>(http => http.BaseAddress = new Uri("https://photos.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<LinkDriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, "app", "s3cret", new Uri("https://app.test/callback")));
        return builder.Build();
    }

    private async Task<(IHost A, IHost B, Member Ada)> NodesAsync(RecordingLedger? onA = null, RecordingLedger? onB = null, TimeSpan? total = null)
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{DriveLinksDb.Table}'") == 0)
        {
            await postgres.ExecuteAsync(DriveLinksDb.Sql);
        }
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (Build(ledger: onA, total: total), Build(ledger: onB, total: total), new Member($"ada@{tenant}", tenant));
    }

    /// <summary>The store's own ledger, watched: what it answers, and what of it fails, as a test says.</summary>
    private static RecordingLedger Watched() => new(new PostgresOAuthGrantLedger());

    /// <summary>One member in two subscopes of a partition (its live and test modes), which share a partition's rows.</summary>
    private static (Member Live, Member Test) Modes()
    {
        var partition = $"t{Guid.CreateVersion7():N}";
        var (live, test) = (WorkScope.Partitioned(partition, "live"), WorkScope.Partitioned(partition, "test"));
        return (new Member($"ada@{live}", live), new Member($"ada@{test}", test));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task<Result<T>> On<T>(IHost node, IOperation<T> operation, Member member) =>
        node.Services.GetRequiredService<Dispatcher>().SendAsync(operation, member, Ct);

    private static string Code() => $"code-{Guid.CreateVersion7():N}";

    private async Task<Guid> ConsentedAsync(IHost node, Member ada, string? code = null)
    {
        code ??= Code();
        var link = Guid.CreateVersion7();
        Assert.True((await On(node, new MakeLink(link, ada.Tenant), ada)).IsSuccess);
        var consented = await On(node, new ConsentLink(link, ada.Tenant, code), ada);
        Assert.True(consented.IsSuccess, consented.Error?.Message);
        return link;
    }

    private int Refreshes => _tokens.Sent.Count(s => s.Body.StartsWith("grant_type=refresh_token", StringComparison.Ordinal));

    [Fact]
    public async Task A_consent_on_one_node_is_sent_with_on_the_other_and_its_code_exchanged_once()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = Guid.CreateVersion7();
        await On(a, new MakeLink(link, ada.Tenant), ada);
        _tokens.Answer = async (_, _) =>
        {
            await Task.Delay(200, Ct);
            return SharedWire.Token("a-1", "r-1");
        };

        var code = Code();
        var both = await Task.WhenAll(On(a, new ConsentLink(link, ada.Tenant, code), ada), On(b, new ConsentLink(link, ada.Tenant, code), ada));
        var files = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.ProviderConsentSuperseded);
        Assert.Single(_tokens.Sent);
        Assert.Equal(3, files.Value);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        // The store holds ciphertext alone.
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_oauth_grant where position('a-1'::bytea in coalesce(access_token, ''::bytea)) > 0 "
            + "or position('r-1'::bytea in coalesce(refresh_token, ''::bytea)) > 0"));
    }

    [Fact]
    public async Task Sends_on_both_nodes_of_an_ended_token_make_one_refresh_and_all_carry_what_it_had()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1", expiresIn: 30));
        var link = await ConsentedAsync(a, ada);
        _tokens.Answer = async (_, _) =>
        {
            await Task.Delay(300, Ct);
            return SharedWire.Token("a-2", "r-2");
        };

        var sends = await Task.WhenAll(Enumerable.Range(0, 8).Select(n => On(n % 2 == 0 ? a : b, new CountLinkFiles(link, ada.Tenant), ada)));

        Assert.All(sends, s => Assert.True(s.IsSuccess, s.Error?.Message));
        Assert.Equal(1, Refreshes);
        Assert.All(_api.Sent, s => Assert.Equal("Bearer a-2", s.Authorization));
    }

    [Fact]
    public async Task A_refresh_whose_answer_never_came_is_spent_on_every_node()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1", expiresIn: 30));
        var link = await ConsentedAsync(a, ada);
        _tokens.Answer = (_, _) => throw new IOException("The connection was lost after the form was written.");

        var onA = await On(a, new CountLinkFiles(link, ada.Tenant), ada);
        var onB = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(LeveeErrors.ProviderConsentRequired, onA.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, onB.Error?.Code);
        Assert.Equal(1, Refreshes);
        Assert.Empty(_api.Sent);
        Assert.Contains(_logs.Entries, e => e.Message.Contains("wasn't sent: its OAuth grant's token wasn't had (provider.consent_required)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reconnect_on_the_other_node_between_a_401_and_its_retry_is_sent_nothing()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("b-1", "rb-1"));
        _api.Answer = async (_, _) =>
        {
            // Another request's, on the other node: none of this send's context goes with it.
            Task<Result<Unit>> reconnect;
            using (ExecutionContext.SuppressFlow())
            {
                reconnect = Task.Run(() => On(b, new ConsentLink(link, ada.Tenant, Code()), ada));
            }
            var reconnected = await reconnect;
            Assert.True(reconnected.IsSuccess, reconnected.Error?.Message);
            return SharedWire.Json(HttpStatusCode.Unauthorized, "{}");
        };

        var files = await On(a, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(0, Refreshes);
    }

    [Fact]
    public async Task A_disconnect_commits_with_its_operation_and_a_rolled_back_one_leaves_the_grant()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);

        var refused = await On(a, new DisconnectLink(link, ada.Tenant, Refuse: true), ada);
        var kept = await On(b, new CountLinkFiles(link, ada.Tenant), ada);
        var disconnected = await On(a, new DisconnectLink(link, ada.Tenant), ada);
        var gone = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(3, kept.Value);
        Assert.True(disconnected.IsSuccess, disconnected.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, gone.Error?.Code);
    }

    [Fact]
    public async Task A_grant_replaced_or_removed_without_its_disconnect_is_refused_and_one_disconnected_is_sent_with_by_no_node()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        var gate = (Loaded: new TaskCompletionSource(), Go: new TaskCompletionSource());
        LinkGates.Held[link] = gate;

        var replaced = await On(b, new DisconnectLink(link, ada.Tenant, Disconnect: false, Regrant: true), ada);
        var removed = await On(b, new DisconnectLink(link, ada.Tenant, Disconnect: false, Remove: true), ada);
        // Node A loads the link, then node B disconnects and replaces its grant before A sends.
        var stale = On(a, new CountLinkFiles(link, ada.Tenant), ada);
        await gate.Loaded.Task;
        var regranted = await On(b, new DisconnectLink(link, ada.Tenant, Regrant: true, Photos: true), ada);
        gate.Go.SetResult();
        var staleSend = await stale;
        LinkGates.Held.TryRemove(link, out var _);
        var fresh = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(ErrorKind.Internal, replaced.Error?.Kind);
        Assert.Equal(ErrorKind.Internal, removed.Error?.Kind);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("was replaced without being disconnected", StringComparison.Ordinal) == true);
        Assert.True(regranted.IsSuccess, regranted.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, staleSend.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, fresh.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("regranted")]
    [InlineData("purged")]
    public async Task A_handle_loaded_before_its_row_changed_consents_to_nothing_and_spends_its_code(string change)
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        var other = await ConsentedAsync(a, ada);
        var exchanged = _tokens.Sent.Count;
        var gate = (Loaded: new TaskCompletionSource(), Go: new TaskCompletionSource());
        LinkGates.Held[link] = gate;
        var code = Code();

        // Node A loads the link to consent with it; node B changes the row and commits before A's consent begins.
        var stale = On(a, new ConsentLink(link, ada.Tenant, code), ada);
        await gate.Loaded.Task;
        var changed = change switch
        {
            "removed" => await On(b, new DisconnectLink(link, ada.Tenant, Remove: true, Photos: true), ada),
            "regranted" => await On(b, new DisconnectLink(link, ada.Tenant, Regrant: true, Photos: true), ada),
            _ => await b.Services.GetRequiredService<Dispatcher>().SendAsync(new PurgeLink(link), new SystemPrincipal("purge"), Ct),
        };
        gate.Go.SetResult();
        var consented = await stale;
        LinkGates.Held.TryRemove(link, out var _);
        var replayed = await On(a, new ConsentLink(other, ada.Tenant, code), ada);

        Assert.True(changed.IsSuccess, changed.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, consented.Error?.Code);
        Assert.Contains("after this operation loaded it", consented.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, replayed.Error?.Code);
        Assert.Contains("delivered before", replayed.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(exchanged, _tokens.Sent.Count);
    }

    [Fact]
    public async Task A_handle_loaded_before_the_platform_removed_its_row_sends_nothing()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        var gate = (Loaded: new TaskCompletionSource(), Go: new TaskCompletionSource());
        LinkGates.Held[link] = gate;

        var stale = On(a, new CountLinkFiles(link, ada.Tenant), ada);
        await gate.Loaded.Task;
        var purged = await b.Services.GetRequiredService<Dispatcher>().SendAsync(new PurgeLink(link), new SystemPrincipal("purge"), Ct);
        gate.Go.SetResult();
        var sent = await stale;
        LinkGates.Held.TryRemove(link, out var _);

        Assert.True(purged.IsSuccess, purged.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, sent.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_grant_replaced_is_disconnected_at_every_provider_that_consented_to_it()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        Assert.True((await On(a, new ConsentLink(link, ada.Tenant, Code(), Photos: true), ada)).IsSuccess);

        var driveOnly = await On(b, new DisconnectLink(link, ada.Tenant, Regrant: true), ada);
        var both = await On(b, new DisconnectLink(link, ada.Tenant, Regrant: true, Photos: true), ada);

        Assert.Equal(ErrorKind.Internal, driveOnly.Error?.Kind);
        Assert.True(both.IsSuccess, both.Error?.Message);
    }

    [Fact]
    public async Task A_row_removed_and_made_again_under_its_key_inherits_no_consent()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);

        var removed = await On(a, new DisconnectLink(link, ada.Tenant, Remove: true, Photos: true), ada);
        await On(b, new MakeLink(link, ada.Tenant), ada);
        var files = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.True(removed.IsSuccess, removed.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, files.Error?.Code);
    }

    [Fact]
    public async Task A_grant_loaded_untracked_is_sent_with_and_one_made_by_its_own_operation_is_refused()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);

        var untracked = await On(b, new CountLinkFiles(link, ada.Tenant, Untracked: true), ada);
        var code = Code();
        var madeHere = await On(a, new MakeAndConsentLink(Guid.CreateVersion7(), ada.Tenant, code), ada);

        Assert.Equal(3, untracked.Value);
        Assert.Equal(ErrorKind.Internal, madeHere.Error?.Kind);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("in the operation that made it", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(_tokens.Sent, s => s.Body.Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_whose_provider_keeps_grants_doesnt_start_without_a_store_that_keeps_them()
    {
        using var host = Build(store: false);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("no store of Levee's keeps grants between nodes", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refresh_whose_end_went_unanswered_after_a_reconnect_on_the_other_node_sends_nothing()
    {
        var watched = Watched();
        var (a, b, ada) = await NodesAsync(onA: watched);
        using var _ = a;
        using var __ = b;
        var link = await ConsentedAsync(a, ada);
        _tokens.Answer = async (_, body) =>
        {
            if (!body.StartsWith("grant_type=refresh_token", StringComparison.Ordinal))
            {
                return SharedWire.Token("b-1", "rb-1");
            }
            // Another request's, on the other node, as the refresh is answered: the member's consent is now another account's,
            // and neither try of this refresh's end reaches the store.
            Task<Result<Unit>> reconnect;
            using (ExecutionContext.SuppressFlow())
            {
                reconnect = Task.Run(() => On(b, new ConsentLink(link, ada.Tenant, Code()), ada));
            }
            Assert.True((await reconnect).IsSuccess);
            watched.FailEnd = RecordingLedger.Fault.Unanswered;
            return SharedWire.Token("former-account", "r-2");
        };
        _api.Answer = (_, _) => Task.FromResult(SharedWire.Json(HttpStatusCode.Unauthorized, "{}"));

        var files = await On(a, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(LeveeErrors.ProviderUnavailable, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_send_waiting_on_the_other_nodes_refresh_of_a_grant_then_disconnected_is_superseded()
    {
        var watched = Watched();
        var (a, b, ada) = await NodesAsync(onB: watched);
        using var _ = a;
        using var __ = b;
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1", expiresIn: 30));
        var link = await ConsentedAsync(a, ada);
        var (refreshing, answer, waiting) = (Signal(), Signal(), Signal());
        _tokens.Answer = async (_, _) =>
        {
            refreshing.TrySetResult();
            await answer.Task;
            return SharedWire.Token("a-2", "r-2");
        };
        watched.AsDecided = found =>
        {
            if (found == "wait")
            {
                waiting.TrySetResult();
            }
            return Task.CompletedTask;
        };

        var refresher = On(a, new CountLinkFiles(link, ada.Tenant), ada);
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var waiter = On(b, new CountLinkFiles(link, ada.Tenant), ada);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var disconnected = await On(a, new DisconnectLink(link, ada.Tenant), ada);
        answer.SetResult();

        Assert.True(disconnected.IsSuccess, disconnected.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, (await waiter).Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, (await refresher).Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_grant_on_a_root_its_subscopes_share_is_one_grant_in_each()
    {
        var (a, b, _) = await NodesAsync();
        using var __ = a;
        using var ___ = b;
        var (live, test) = Modes();
        var link = await ConsentedAsync(a, live);

        var fromTest = await On(b, new CountLinkFiles(link, test.Tenant), test);
        var fromLive = await On(a, new CountLinkFiles(link, live.Tenant), live);

        Assert.Equal(3, fromTest.Value);
        Assert.Equal(3, fromLive.Value);
        Assert.Single(_tokens.Sent);
    }

    [Fact]
    public async Task A_grant_its_subscopes_share_disconnected_in_one_is_sent_with_by_no_handle_another_loaded()
    {
        var (a, b, _) = await NodesAsync();
        using var __ = a;
        using var ___ = b;
        var (live, test) = Modes();
        var link = await ConsentedAsync(a, live);
        var gate = (Loaded: new TaskCompletionSource(), Go: new TaskCompletionSource());
        LinkGates.Held[link] = gate;

        // Node A loads the link in live mode; node B, in test mode, disconnects and replaces its grant before A sends.
        var stale = On(a, new CountLinkFiles(link, live.Tenant), live);
        await gate.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var regranted = await On(b, new DisconnectLink(link, test.Tenant, Regrant: true, Photos: true), test);
        gate.Go.SetResult();
        var staleSend = await stale;
        LinkGates.Held.TryRemove(link, out var _);

        Assert.True(regranted.IsSuccess, regranted.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, staleSend.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_refresh_still_running_past_the_calls_time_is_kept_after_its_operation_ends()
    {
        var watched = Watched();
        var (a, b, ada) = await NodesAsync(onA: watched, total: TimeSpan.FromSeconds(10));
        using var _ = a;
        using var __ = b;
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1", expiresIn: 30));
        var link = await ConsentedAsync(a, ada);
        var (answer, ended) = (Signal(), Signal());
        // Claimed five of the call's ten seconds in, so the exchange's own ten run past the call's.
        watched.AsDecided = async found =>
        {
            if (found == "claimed")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), Ct);
            }
        };
        watched.Ended = () => ended.TrySetResult();
        _tokens.Answer = async (_, _) =>
        {
            await answer.Task;
            return SharedWire.Token("a-2", "r-2");
        };

        var late = await On(a, new CountLinkFiles(link, ada.Tenant), ada).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        watched.AsDecided = null;
        answer.SetResult();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var next = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error?.Code);
        Assert.Equal(3, next.Value);
        Assert.Equal(1, Refreshes);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_row_handed_another_rows_grant_value_is_removed_only_once_its_own_grant_is_disconnected()
    {
        var (a, b, ada) = await NodesAsync();
        using var _ = a;
        using var __ = b;
        var (one, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await On(a, new MakeTwinLinks(one, other, ada.Tenant), ada)).IsSuccess);
        Assert.True((await On(a, new ConsentLink(other, ada.Tenant, Code()), ada)).IsSuccess);

        var removed = await On(b, new RemoveTwin(one, other, ada.Tenant), ada);
        var files = await On(b, new CountLinkFiles(other, ada.Tenant), ada);

        Assert.Equal(ErrorKind.Internal, removed.Error?.Kind);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("was removed without being disconnected", StringComparison.Ordinal) == true);
        Assert.Equal(3, files.Value);
    }

    [Fact]
    public async Task A_refresh_sent_again_before_its_connection_was_made_after_its_operation_ended_still_ends_its_claim()
    {
        var watched = Watched();
        var (a, b, ada) = await NodesAsync(onA: watched, total: TimeSpan.FromSeconds(10));
        using var _ = a;
        using var __ = b;
        _tokens.Answer = (_, _) => Task.FromResult(SharedWire.Token("a-1", "r-1", expiresIn: 30));
        var link = await ConsentedAsync(a, ada);
        var (first, ended) = (true, Signal());
        watched.AsDecided = async found =>
        {
            if (found == "claimed")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), Ct);
            }
        };
        watched.Ended = () => ended.TrySetResult();
        // Its first connection never made, past the call's time; sent again once its operation has ended.
        _tokens.Answer = async (_, _) =>
        {
            if (first)
            {
                first = false;
                await Task.Delay(TimeSpan.FromSeconds(6), Ct);
                throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
            }
            return SharedWire.Token("a-2", "r-2");
        };
        var hands = watched.Hands;

        var late = await On(a, new CountLinkFiles(link, ada.Tenant), ada).WaitAsync(TimeSpan.FromSeconds(20), Ct);
        watched.AsDecided = null;
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var next = await On(b, new CountLinkFiles(link, ada.Tenant), ada);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error?.Code);
        Assert.Equal(2, watched.Hands - hands);
        Assert.Equal(3, next.Value);
        Assert.Equal(2, Refreshes);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
    }
}
