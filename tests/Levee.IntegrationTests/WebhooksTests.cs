using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Levee.Webhooks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Outbound webhooks as the app's own role: each delivery recorded in its write's transaction, sent after it commits through the
/// app's delivery operation by Levee's job, signed by the endpoint's secret, retried, logged, replayed and turned off, and
/// never sent where the write rolled back or the endpoint resolves privately.
/// </summary>
public sealed class WebhooksTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Host = "hooks.webhooks.test";
    private const string Url = $"https://{Host}/in/w-41?token=catch-hook-token";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-webhooks-ring-");

    private readonly Logs _logs = new();

    private VendorWire _wire = null!;

    private EndpointResolver _resolver = null!;

    public void Dispose()
    {
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    private (IHost Host, Dispatcher Dispatcher, string Tenant, Member Member) Start(Action<WebhookOptions>? configure = null,
        Func<WebhookDue, IOperation<Unit>>? deliver = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<HooksDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Webhooks(w =>
        {
            if (deliver is null)
            {
                w.Deliver(due => new DeliverHookEvent(due.Delivery, due.Scope));
            }
            else
            {
                w.Deliver(due => (DeliverHookQuietly)deliver(due));
            }
            w.RetryAfter = TimeSpan.Zero;
            configure?.Invoke(w);
        }));
        builder.Services.AddLeveePostgres<HooksDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-webhooks-tests").PersistKeysToFileSystem(_ring);
        _wire = builder.Services.AddLeveeVendorWire("levee_webhooks");
        _resolver = builder.Services.AddLeveeEndpointResolver().Resolves(Host, "93.184.216.34");
        var host = builder.Build();
        SettledAsync().GetAwaiter().GetResult();
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (host, host.Services.GetRequiredService<Dispatcher>(), tenant, new Member($"ada@{tenant}", tenant));
    }

    private static Task<int> RunAsync(IHost host) => ActivatorUtilities.CreateInstance<SendWebhooksWorker>(host.Services).RunAsync(Ct);

    /// <summary>The job sends every tenant's due deliveries: an earlier test's still pending would be this one's to send.</summary>
    private Task SettledAsync() => postgres.ExecuteAsync("update levee_webhook_delivery set state = 'failed' where state = 'pending'");

    private static async Task<(Guid Id, string Secret)> SubscribedAsync(Dispatcher dispatcher, string tenant, Member member, params string[] events) =>
        await SubscribedAsync(dispatcher, tenant, member, Url, events);

    private static async Task<(Guid Id, string Secret)> SubscribedAsync(Dispatcher dispatcher, string tenant, Member member, string url, string[] events)
    {
        var id = Guid.CreateVersion7();
        var subscribed = await dispatcher.SendAsync(new SubscribeHook(id, tenant, url, events), member, Ct);
        Assert.True(subscribed.IsSuccess, subscribed.Error?.Message);
        return (id, subscribed.Value.Secret);
    }

    private async Task NotedAsync(Dispatcher dispatcher, string tenant, Member member, string body, bool track = false)
    {
        var noted = await dispatcher.SendAsync(new NoteHook(Guid.CreateVersion7(), tenant, body, track), member, Ct);
        Assert.True(noted.IsSuccess, noted.Error?.Message);
    }

    private Task<string> AuditIdAsync(string tenant, string operation) =>
        postgres.TextAsync("select id::text from levee_audit where scope = $1 and operation = $2 order by at desc limit 1", tenant, operation);

    private static async Task<IReadOnlyList<HookDeliveryView>> DeliveriesAsync(Dispatcher dispatcher, Guid endpoint, string tenant, Member member) =>
        (await dispatcher.SendAsync(new ListHookDeliveries(endpoint, tenant), member, Ct)).Value!;

    [Fact]
    public async Task A_committed_write_is_sent_to_each_endpoint_subscribed_signed_and_identified_by_its_events_id()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, secret) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note", "Hook Noted");
        _wire.Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.NoContent);

        await NotedAsync(dispatcher, tenant, ada, "first", track: true);
        var audit = await AuditIdAsync(tenant, "hooks_probe.note");
        Assert.Equal(2, await RunAsync(host));

        Assert.Equal(2, _wire.Sent.Count);
        Assert.All(_wire.Sent, s => Assert.True(s.SignedWith(secret)));
        Assert.All(_wire.Sent, s => Assert.Equal("{endpoint}", s.Path));
        var operation = Assert.Single(_wire.Sent, s => s.Header("webhook-id") == audit);
        var tracked = Assert.Single(_wire.Sent, s => s.Header("webhook-id") == $"{audit}:1");
        Assert.Contains("\"type\":\"hooks_probe.note\"", operation.Body, StringComparison.Ordinal);
        Assert.Contains("\"body\":\"first\"", operation.Body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"Hook Noted\"", tracked.Body, StringComparison.Ordinal);
        Assert.All(await DeliveriesAsync(dispatcher, endpoint, tenant, ada), d => Assert.Equal(("Sent", 1, "ok"), (d.State, d.Attempts, d.LastOutcome)));
        Assert.Equal(0, await RunAsync(host));
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("catch-hook-token", StringComparison.Ordinal) || e.Message.Contains("w-41", StringComparison.Ordinal));
    }

    /// <summary>
    /// A write that fails after tracking its event has no record, so nothing; and the trigger itself, fired by the audit's writer
    /// in a transaction of the app's role, records a delivery that transaction sees and its rollback takes away.
    /// </summary>
    [Fact]
    public async Task A_write_that_rolls_back_records_and_sends_nothing()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note", "Hook Noted");

        var failed = await dispatcher.SendAsync(new NoteHook(Guid.CreateVersion7(), tenant, "never", Track: true, Fail: true), ada, Ct);
        Assert.False(failed.IsSuccess);

        await using (var connection = new NpgsqlConnection(postgres.App))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var scoped = new NpgsqlCommand(
                "select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.subject', 'ada', true)", connection, transaction);
            scoped.Parameters.AddWithValue(tenant);
            await scoped.ExecuteNonQueryAsync(Ct);
            await using var audit = new NpgsqlCommand(
                "select levee_audit_write(gen_random_uuid(), $1, 'ada', 'hooks_probe.note', '{}'::jsonb, '[]'::jsonb, '{\"event\":\"hooks_probe.note\"}'::jsonb)", connection, transaction);
            audit.Parameters.AddWithValue(tenant);
            await audit.ExecuteNonQueryAsync(Ct);
            // An earlier release's writer says no event: the operation's own records nothing.
            await using var earlier = new NpgsqlCommand("select levee_audit_write(gen_random_uuid(), $1, 'ada', 'hooks_probe.note', '{}'::jsonb)", connection, transaction);
            earlier.Parameters.AddWithValue(tenant);
            await earlier.ExecuteNonQueryAsync(Ct);
            await using var seen = new NpgsqlCommand("select count(*) from levee_webhook_deliveries($1)", connection, transaction);
            seen.Parameters.AddWithValue(endpoint);
            Assert.Equal(1L, (long)(await seen.ExecuteScalarAsync(Ct))!);
            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_webhook_delivery where endpoint = $1", endpoint));
        Assert.Equal(0, await RunAsync(host));
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task Who_gets_an_event_is_fixed_as_its_write_commits()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();

        await NotedAsync(dispatcher, tenant, ada, "before");
        var before = await AuditIdAsync(tenant, "hooks_probe.note");
        Assert.True((await dispatcher.SendAsync(new UnsubscribeHook(endpoint, tenant), ada, Ct)).Value);
        await NotedAsync(dispatcher, tenant, ada, "after");
        await RunAsync(host);

        var sent = Assert.Single(_wire.Sent);
        Assert.Equal(before, sent.Header("webhook-id"));
        Assert.Empty((await dispatcher.SendAsync(new ListHooks(tenant), ada, Ct)).Value!);
    }

    [Fact]
    public async Task A_failed_attempt_is_logged_and_retried_and_a_replay_sends_exactly_what_was_recorded()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, secret) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.BadRequest).Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.NoContent);
        await NotedAsync(dispatcher, tenant, ada, "retried");

        // Due again at once (RetryAfter is zero here), so the run that failed it sends it again.
        await RunAsync(host);
        var sent = Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada));
        Assert.Equal(("Sent", 2), (sent.State, sent.Attempts));
        Assert.Equal($"1:{LeveeErrors.ProviderUnexpectedResponse}:true,2:ok:false", await postgres.TextAsync(
            "select string_agg(n || ':' || outcome || ':' || receiver, ',' order by n) from levee_webhook_attempt where delivery = $1", sent.Id));

        Assert.True((await dispatcher.SendAsync(new ReplayHook(sent.Id, tenant), ada, Ct)).Value);
        await RunAsync(host);

        Assert.Equal(3, _wire.Sent.Count);
        Assert.Equal(_wire.Sent[1].Body, _wire.Sent[2].Body);
        Assert.Equal(_wire.Sent[1].Header("webhook-id"), _wire.Sent[2].Header("webhook-id"));
        Assert.True(_wire.Sent[2].SignedWith(secret));
        Assert.Equal(("Sent", 3), (Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada)) is var replayed ? (replayed.State, replayed.Attempts) : default));
    }

    [Fact]
    public async Task A_delivery_out_of_attempts_has_failed_until_a_replay()
    {
        var (host, dispatcher, tenant, ada) = Start(w => w.Attempts = 2);
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.BadRequest).Answers(HttpStatusCode.BadRequest).Answers(HttpStatusCode.NoContent);
        await NotedAsync(dispatcher, tenant, ada, "spent");

        await RunAsync(host);
        await RunAsync(host);
        Assert.Equal(0, await RunAsync(host));
        var spent = Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada));
        Assert.Equal(("Failed", 2), (spent.State, spent.Attempts));

        await dispatcher.SendAsync(new ReplayHook(spent.Id, tenant), ada, Ct);
        await RunAsync(host);

        Assert.Equal(("Sent", 3), Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada)) is var sent ? (sent.State, sent.Attempts) : default);
    }

    [Fact]
    public async Task A_rotated_secret_signs_beside_the_one_before_until_its_overlap_passes()
    {
        var (host, dispatcher, tenant, ada) = Start(w => w.Overlap = TimeSpan.FromHours(1));
        using var _ = host;
        var (endpoint, first) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();

        var rotated = (await dispatcher.SendAsync(new RotateHook(endpoint, tenant), ada, Ct)).Value!.Secret;
        await NotedAsync(dispatcher, tenant, ada, "overlapping");
        await RunAsync(host);

        var overlapping = Assert.Single(_wire.Sent);
        Assert.NotEqual(first, rotated);
        Assert.True(overlapping.SignedWith(first) && overlapping.SignedWith(rotated));

        await postgres.ExecuteAsync($"update levee_webhook_endpoint set older_until = now() - interval '1 second' where id = '{endpoint}'");
        await NotedAsync(dispatcher, tenant, ada, "moved");
        await RunAsync(host);

        Assert.True(_wire.Sent[1].SignedWith(rotated));
        Assert.False(_wire.Sent[1].SignedWith(first));
    }

    [Fact]
    public async Task An_endpoint_failing_in_a_row_is_turned_off_where_its_tenant_sees_it_and_its_tenant_turns_it_on()
    {
        var (host, dispatcher, tenant, ada) = Start(w => w.TurnOffAfter = 2);
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.BadRequest).Answers(HttpStatusCode.Gone).Answers(HttpStatusCode.NoContent).Answers(HttpStatusCode.NoContent);
        await NotedAsync(dispatcher, tenant, ada, "failing");

        await RunAsync(host);
        await RunAsync(host);
        var off = Assert.Single((await dispatcher.SendAsync(new ListHooks(tenant), ada, Ct)).Value!);
        Assert.NotNull(off.OffAt);
        Assert.Contains("2 failed attempts in a row", off.OffReason, StringComparison.Ordinal);

        await NotedAsync(dispatcher, tenant, ada, "held while off");
        Assert.Equal(0, await RunAsync(host));
        var held = _wire.Sent.Count;

        Assert.True((await dispatcher.SendAsync(new TurnHookOn(endpoint, tenant), ada, Ct)).Value);
        Assert.Equal(2, await RunAsync(host));

        Assert.Equal(held + 2, _wire.Sent.Count);
        Assert.Null(Assert.Single((await dispatcher.SendAsync(new ListHooks(tenant), ada, Ct)).Value!).OffAt);
    }

    [Fact]
    public async Task A_private_address_is_refused_as_its_endpoint_is_subscribed_and_again_as_it_connects()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;

        var literal = await dispatcher.SendAsync(new SubscribeHook(Guid.CreateVersion7(), tenant, "https://10.0.0.7/hook", ["hooks_probe.note"]), ada, Ct);
        Assert.Equal(LeveeErrors.ProviderEndpointRefused, literal.Error?.Code);

        _resolver.Resolves("rebound.webhooks.test", "10.0.0.8");
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "https://rebound.webhooks.test/hook", ["hooks_probe.note"]);
        await NotedAsync(dispatcher, tenant, ada, "private");
        await RunAsync(host);

        Assert.Empty(_wire.Sent);
        Assert.Equal(LeveeErrors.ProviderDestinationRefused, Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada)).LastOutcome);
    }

    [Fact]
    public async Task Only_a_name_the_catalog_publishes_to_a_tenant_is_subscribed_to()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;

        foreach (var name in new[] { "nope", "hooks_probe.count", "hooks_probe.internal", "hooks_probe.renamed" })
        {
            var refused = await dispatcher.SendAsync(new SubscribeHook(Guid.CreateVersion7(), tenant, Url, [name]), ada, Ct);
            Assert.Equal(LeveeErrors.WebhookEventUnknown, refused.Error?.Code);
        }
        await SubscribedAsync(dispatcher, tenant, ada, "Hook Renamed");
    }

    /// <summary>The secret a subscription answers is kept from the audit, so from another endpoint's payload, and a keyed repeat issues none.</summary>
    [Fact]
    public async Task A_subscriptions_secret_and_url_reach_no_other_endpoint_and_a_repeat_issues_none()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.subscribe");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        var keyed = new SubscribeHook(Guid.CreateVersion7(), tenant, "https://hooks.webhooks.test/in/second?token=second-token", ["hooks_probe.note"]);

        var second = await dispatcher.SendAsync(keyed, ada, "subscribe-once", Ct);
        var again = await dispatcher.SendAsync(keyed, ada, "subscribe-once", Ct);
        await RunAsync(host);

        Assert.True(second.IsSuccess, second.Error?.Message);
        Assert.Equal(LeveeErrors.IdempotencyReplayed, again.Error?.Code);
        // Its own subscription, and the second: each committed with the endpoint subscribed.
        Assert.Equal(2, _wire.Sent.Count);
        Assert.All(_wire.Sent, told =>
        {
            Assert.DoesNotContain(second.Value!.Secret, told.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("second-token", told.Body, StringComparison.Ordinal);
            Assert.Contains("[secret]", told.Body, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_renamed_operation_is_delivered_under_the_name_this_release_publishes()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "Hook Renamed");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        await postgres.ExecuteAsync($"update levee_webhook_endpoint set names = array['hooks_probe.renamed', 'hooks_probe.internal'] where id = '{endpoint}'");

        Assert.True((await dispatcher.SendAsync(new RenamedHookWrite(tenant), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new InternalHookWrite(tenant), ada, Ct)).IsSuccess);
        await RunAsync(host);

        // Subscribed by a name this release no longer publishes (renamed; internal): neither is recorded.
        Assert.Empty(_wire.Sent);
    }

    /// <summary>What counts toward turning an endpoint off is its own answer: a handler that swallows it still has it counted, one that never sends doesn't.</summary>
    [Fact]
    public async Task An_endpoints_refusal_counts_whatever_the_handler_answers_and_a_send_never_made_doesnt()
    {
        var (host, dispatcher, tenant, ada) = Start(w => w.TurnOffAfter = 1, due => new DeliverHookQuietly(due.Delivery, due.Scope));
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.BadRequest);
        await NotedAsync(dispatcher, tenant, ada, "swallowed");

        await RunAsync(host);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada)).LastOutcome);
        Assert.NotNull(Assert.Single((await dispatcher.SendAsync(new ListHooks(tenant), ada, Ct)).Value!).OffAt);
    }

    [Fact]
    public async Task A_delivery_sent_outside_its_claim_is_refused_and_sends_nothing()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        await NotedAsync(dispatcher, tenant, ada, "unclaimed");
        var delivery = Guid.Parse(await postgres.TextAsync("select id::text from levee_webhook_delivery where scope = $1", tenant));

        var bySender = await dispatcher.SendAsync(new DeliverHookEvent(delivery, tenant), WebhookSender.Principal, Ct);

        Assert.False(bySender.IsSuccess);
        Assert.Empty(_wire.Sent);
        Assert.Equal(LeveeErrors.Internal, bySender.Error?.Code);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("asked IWebhooks to send a delivery", StringComparison.Ordinal) == true);
    }

    /// <summary>Levee's job's functions, called as the app's role by anything but the sender at the platform's scope, refuse; a delivery opens in its own scope alone.</summary>
    [Fact]
    public async Task The_jobs_functions_refuse_every_caller_but_its_sender_and_a_delivery_opens_in_its_scope_alone()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        await NotedAsync(dispatcher, tenant, ada, "guarded");
        var delivery = Guid.Parse(await postgres.TextAsync("select id::text from levee_webhook_delivery where scope = $1", tenant));
        await postgres.ExecuteAsync($"update levee_webhook_delivery set claim = '00000000-0000-0000-0000-000000000001', claimed_until = now() + interval '1 hour' where id = '{delivery}'");

        async Task<object?> AsAppAsync(string scope, string platform, string subject, string system, string sql)
        {
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var set = new NpgsqlCommand(
                "select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true), set_config('levee.subject', $3, true), set_config('levee.system', $4, true)",
                connection, transaction);
            set.Parameters.AddWithValue(scope);
            set.Parameters.AddWithValue(platform);
            set.Parameters.AddWithValue(subject);
            set.Parameters.AddWithValue(system);
            await set.ExecuteNonQueryAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteScalarAsync(Ct);
        }

        var notSystem = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("", "on", WebhookSender.Subject, "off", "select count(*) from levee_webhook_due(1, '1 minute')"));
        var aTenant = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant, "off", WebhookSender.Subject, "on", "select count(*) from levee_webhook_due(1, '1 minute')"));
        var open = $"select count(*) from levee_webhook_open('{delivery}', '00000000-0000-0000-0000-000000000001')";
        var sibling = await AsAppAsync($"{tenant}:test", "off", WebhookSender.Subject, "on", open);
        var own = await AsAppAsync(tenant, "off", WebhookSender.Subject, "on", open);
        var member = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(tenant, "off", ada.Subject, "off", open));

        Assert.Equal("42501", notSystem.SqlState);
        Assert.Equal("42501", aTenant.SqlState);
        Assert.Equal("42501", member.SqlState);
        Assert.Equal(0L, sibling);
        Assert.Equal(1L, own);
    }

    /// <summary>
    /// A tenant's endpoints are its whole scope's: a caller held to a holder inside it manages none of them, in the port and in
    /// the database, and a holder's write, which may carry what the scope's own callers can't read, records nothing.
    /// </summary>
    [Fact]
    public async Task A_holder_inside_the_scope_manages_no_endpoint_and_its_writes_record_nothing()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        var agent = new TenantAgent($"agent@{tenant}", tenant, "agent:7");

        var subscribed = await dispatcher.SendAsync(new SubscribeHook(Guid.CreateVersion7(), tenant, Url, ["hooks_probe.note"]), agent, Ct);
        var listed = await dispatcher.SendAsync(new ListHooks(tenant), agent, Ct);
        var noted = await dispatcher.SendAsync(new NoteHook(Guid.CreateVersion7(), tenant, "held"), agent, Ct);
        await RunAsync(host);

        Assert.Equal(LeveeErrors.Internal, subscribed.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, listed.Error?.Code);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("held to a holder", StringComparison.Ordinal) == true);
        Assert.True(noted.IsSuccess, noted.Error?.Message);
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_webhook_delivery where endpoint = $1", endpoint));

        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var held = new NpgsqlCommand(
            "select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.holder', 'agent:7', true)", connection, transaction);
        held.Parameters.AddWithValue(tenant);
        await held.ExecuteNonQueryAsync(Ct);
        await using var list = new NpgsqlCommand("select count(*) from levee_webhook_list()", connection, transaction);
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => list.ExecuteScalarAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task An_endpoint_is_changed_by_a_declared_write_and_never_by_an_operation_declaring_only_a_vendors_effect()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");

        var outside = await dispatcher.SendAsync(new UnsubscribeHookOutside(endpoint, tenant), ada, Ct);
        var kept = (await dispatcher.SendAsync(new ListHooks(tenant), ada, Ct)).Value;
        var written = await dispatcher.SendAsync(new UnsubscribeHook(endpoint, tenant), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, outside.Error?.Code);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message == WebhookChecks.WebhooksOutsideScope.Format("hooks_probe.unsubscribe_outside", "unsubscribe an endpoint",
            "without declaring a write", "change them from the scope's own write (IScopedOperation, Effects.Write)"));
        Assert.Contains(kept, h => h.Id == endpoint);
        Assert.True(written.Value);
    }

    /// <summary>A claim its endpoint was turned off under, before its send, is given back unattempted: its budget untouched, sent once the endpoint is on.</summary>
    [Fact]
    public async Task A_delivery_claimed_as_its_endpoint_turned_off_is_given_back_unattempted()
    {
        var (host, dispatcher, tenant, ada) = Start(w => w.Attempts = 1);
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        await NotedAsync(dispatcher, tenant, ada, "claimed, then off");
        var delivery = Guid.Parse(await postgres.TextAsync("select id::text from levee_webhook_delivery where endpoint = $1", endpoint));
        var claim = Guid.CreateVersion7();
        await postgres.ExecuteAsync($"update levee_webhook_delivery set claim = '{claim}', claimed_until = now() + interval '5 minutes' where id = '{delivery}'; "
            + $"update levee_webhook_endpoint set off_at = now(), off_reason = 'by hand' where id = '{endpoint}'");
        var worker = ActivatorUtilities.CreateInstance<SendWebhooksWorker>(host.Services);
        var options = host.Services.GetRequiredService<WebhookOptions>();

        await worker.ProcessAsync(options.Delivery!, new SendWebhooksWorker.Due { Id = delivery, Scope = tenant, Claim = claim }, Ct);

        Assert.Empty(_wire.Sent);
        Assert.Equal("pending|0|0|", await postgres.TextAsync(
            "select state || '|' || attempts || '|' || budget || '|' || coalesce(claim::text, '') from levee_webhook_delivery where id = $1", delivery));
        Assert.True((await dispatcher.SendAsync(new TurnHookOn(endpoint, tenant), ada, Ct)).Value);
        Assert.Equal(1, await RunAsync(host));
        Assert.Equal("Sent", Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada)).State);
    }

    /// <summary>A delivery is kept for its retention from when it was last sent or failed, never from when it was recorded.</summary>
    [Fact]
    public async Task A_delivery_is_kept_from_when_it_ended_not_from_when_it_was_recorded()
    {
        var (host, dispatcher, tenant, ada) = Start();
        using var _ = host;
        var (endpoint, _) = await SubscribedAsync(dispatcher, tenant, ada, "hooks_probe.note");
        _wire.Answers(HttpStatusCode.NoContent).EveryTime();
        await NotedAsync(dispatcher, tenant, ada, "long held");
        await NotedAsync(dispatcher, tenant, ada, "long ended");
        await RunAsync(host);
        await postgres.ExecuteAsync($"update levee_webhook_delivery set recorded_at = now() - interval '40 days' where endpoint = '{endpoint}'; "
            + $"update levee_webhook_delivery set ended_at = now() - interval '40 days' where endpoint = '{endpoint}' and body -> 'data' -> 'input' ->> 'body' = 'long ended'");

        await RunAsync(host);

        var kept = Assert.Single(await DeliveriesAsync(dispatcher, endpoint, tenant, ada));
        Assert.Equal("Sent", kept.State);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_webhook_delivery where endpoint = $1 and body -> 'data' -> 'input' ->> 'body' = 'long held'", endpoint));
    }

    [Fact]
    public void A_delivery_with_no_jobs_to_send_it_refuses_the_start()
    {
        var delivery = new WebhookOptions().Deliver(d => new DeliverHookEvent(d.Delivery, d.Scope)).Delivery!;
        var bare = new ServiceCollection().BuildServiceProvider();
        var (host, _, _, _) = Start();
        using var _ = host;

        Assert.Contains("no jobs are registered", WebhooksCheck.Jobs(delivery, bare), StringComparison.Ordinal);
        using var scope = host.Services.CreateScope();
        Assert.Null(WebhooksCheck.Jobs(delivery, scope.ServiceProvider));
    }

    [Fact]
    public async Task The_module_holds_its_tables_from_the_apps_role_and_its_trigger_on_the_audit()
    {
        var (host, dispatcher, _, _) = Start();
        using var _ = host;
        Task<IReadOnlyList<string>> CheckedAsync(bool atStart) => dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), WebhookSender.Principal, "the module's checks",
            (services, ct) =>
            {
                var check = services.GetServices<IModuleCheck>().OfType<WebhooksCheck>().Single();
                var db = services.GetRequiredService<DbContext>();
                return atStart ? check.AtStartAsync(db, ct) : check.IsolationAsync(db, ct);
            }, Ct);

        Assert.Empty(await CheckedAsync(atStart: false));
        Assert.Empty(await CheckedAsync(atStart: true));
        await postgres.ExecuteAsync("alter table levee_audit disable trigger levee_webhook_record; grant select on levee_webhook_delivery to app");
        try
        {
            Assert.Contains("levee_webhook_record", Assert.Single(await CheckedAsync(atStart: true)), StringComparison.Ordinal);
            Assert.Contains("select on public.levee_webhook_delivery", Assert.Single(await CheckedAsync(atStart: false)), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("alter table levee_audit enable trigger levee_webhook_record; revoke select on levee_webhook_delivery from app");
        }
    }

    [Fact]
    public void A_delivery_operation_is_held_to_how_Levees_job_sends_it()
    {
        static IEnumerable<string> Problems<T>(Func<WebhookDue, T> deliver) where T : IOperation<Unit>
        {
            var catalog = Levee.Generated.LeveeComposition.Catalog;
            var options = new WebhookOptions().Deliver(deliver);
            return WebhooksCheck.Delivery(options, catalog, new Handled());
        }

        Assert.Empty(Problems(d => new DeliverHookEvent(d.Delivery, d.Scope)));
        Assert.Contains(Problems(d => new DeliverHookEvent(d.Delivery, "elsewhere")), p => p.Contains("its ScopeKey the delivery's Scope", StringComparison.Ordinal));
        Assert.Contains(Problems(d => new NoteHook(d.Delivery, d.Scope, "")), p => p.Contains("isn't Internal", StringComparison.Ordinal));
        Assert.Null(WebhooksCheck.KeyRing(new EphemeralDataProtectionProvider()));
        Assert.Contains("no Data Protection key ring", WebhooksCheck.KeyRing(null), StringComparison.Ordinal);
    }

    /// <summary>Scheduled where a process works a queue and a delivery is declared, at the options' period; a process that only enqueues schedules none.</summary>
    [Fact]
    public void Levees_job_is_scheduled_where_the_process_works_a_queue_at_its_period()
    {
        List<string> Scheduled(bool works, bool delivers = true)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLeveeOperations(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), o => o.Webhooks(w =>
            {
                if (delivers)
                {
                    w.Deliver(due => new DeliverHookEvent(due.Delivery, due.Scope));
                }
                w.Every = TimeSpan.FromSeconds(2);
            }));
            services.AddLeveeOxbow(works ? postgres.JobsSource : null, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new global::Oxbow.QueueOptions();
                }
            }).AddLeveeJobs();
            return [.. services.BuildServiceProvider().GetRequiredService<Microsoft.Extensions.Options.IOptions<global::Oxbow.OxbowOptions>>().Value.PeriodicJobs
                .Select(j => j.Name).Where(n => n == "levee_webhooks_send").OfType<string>()];
        }

        Assert.Single(Scheduled(works: true));
        Assert.Empty(Scheduled(works: false));
        Assert.Empty(Scheduled(works: true, delivers: false));
    }

    private sealed class Handled : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => true;
    }
}
