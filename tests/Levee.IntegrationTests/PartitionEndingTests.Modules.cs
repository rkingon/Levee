using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Each module's part of a partition's ending, as the runtime role: its rows of every scope of the partition ended and no other
/// partition's; an open credential receipt holding it; every issue, invitation, subscription, redemption and replay held to the
/// partition's fence, racing the ending in each order and after its <c>EndAsync</c> in the same write; a webhook's and a vendor's
/// delivery in each state; and an installation whose module predates its part refused until the module's installed again.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private const string KeyLead = "lvk_";
    private const string None = "{}";
    private const string ClientLead = "acme_";
    private const string Hash = "decode(repeat('00', 32), 'hex')";
    private const string AsStaff = "select set_config('levee.platform', 'on', true), set_config('levee.subject', 'sam', true)";
    private const string AsSender = $"select set_config('levee.system', 'on', true), set_config('levee.subject', '{WebhookSender.Subject}', true)";

    /// <summary>A transaction of the runtime role's, held open until the test commits or rolls it back.</summary>
    private sealed class Runtime(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection => connection;

        public NpgsqlTransaction Transaction => transaction;

        public async Task<object?> RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 30 };
            return await command.ExecuteScalarAsync(Ct);
        }

        public Task CommitAsync() => transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static async Task<Runtime> BeginAsync(string app, string settings)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        var runtime = new Runtime(connection, await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct));
        await runtime.RunAsync(settings);
        return runtime;
    }

    private static string AsScope(string scope, string subject = "ada") =>
        $"select set_config('levee.scope', '{scope}', true), set_config('levee.subject', '{subject}', true), levee_partition_fence('{scope}', 'shared')";

    /// <summary>
    /// The ending's own write as the runtime role runs it, at <paramref name="partition"/>'s key: <paramref name="during"/> after
    /// its <c>levee_partition_end</c>, then its finish and commit. Its refusal, or null.
    /// </summary>
    private static async Task<string?> EndBySqlAsync(string app, string partition, string? during = null)
    {
        await using var ending = await BeginAsync(app, $"""
            select set_config('levee.scope', '{partition}', true), set_config('levee.subject', 'ada', true), set_config('levee.ends', 'on', true),
              levee_partition_fence('{partition}', 'exclusive')
            """);
        if (await ending.RunAsync("select o_refused from levee_partition_end()") is string refused)
        {
            return refused;
        }
        if (during is not null)
        {
            await ending.RunAsync(during);
        }
        await ending.RunAsync("select count(*) from levee_partition_end_finish()");
        await ending.CommitAsync();
        return null;
    }

    private static string ModuleRows(string partition) => $"""
        insert into levee_api_key (id, lead, prefix, hash, scope_key, access, issued_by, holder) values
          (gen_random_uuid(), '{KeyLead}', 'k-{partition}', {Hash}, '{partition}', array['ending.read'], 'ada', null),
          (gen_random_uuid(), '{KeyLead}', 'k-{partition}-test', {Hash}, '{partition}:test', array['ending.read'], 'ada', 'agent-1');
        insert into levee_registered_client (id, client_id, hash, scope_key, access, issued_by, handed_over_at) values
          (gen_random_uuid(), '{ClientLead}c-{partition}', {Hash}, '{partition}', array['ending.read'], 'ada', now()),
          (gen_random_uuid(), '{ClientLead}c-{partition}-test', {Hash}, '{partition}:test', array['ending.read'], 'ada', null);
        insert into levee_invitation (id, partition, address, canonical, declared_roles, invited_by, expires_at) values
          (gen_random_uuid(), '{partition}', 'cy@example.test', 'cy@example.test', array['reader'], 'ada', now() + interval '7 days');
        insert into levee_webhook_endpoint (id, scope, endpoint, secret_a, names, subscribed_by) values
          (gen_random_uuid(), '{partition}', 'https://example.test', '\x01', array['ending.note'], 'ada'),
          (gen_random_uuid(), '{partition}:test', 'https://example.test', '\x01', array['ending.note'], 'ada');
        insert into levee_webhook_delivery (id, endpoint, scope, message, event, body, recorded_at)
          select gen_random_uuid(), e.id, e.scope, 'm-' || e.scope, 'ending.note', '{None}', now() from levee_webhook_endpoint e where e.scope in ('{partition}', '{partition}:test');
        insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, bound_partition, handed_to, bound_holder, payload, max_attempts) values
          (gen_random_uuid(), 'src', 'ns', 'vendor', 'scope-{partition}', 'c1', 's', '{partition}:test', null, null, 'agent-1', 'p', 5),
          (gen_random_uuid(), 'src', 'ns', 'vendor', 'partition-{partition}', 'c1', 's', null, '{partition}', null, null, 'p', 5),
          (gen_random_uuid(), 'src', 'ns', 'vendor', 'handed-{partition}', 'c1', 's', null, null, '{partition}', null, 'p', 5);
        """;

    /// <summary>What's live of a partition's rows in each module, as the owner reads them across every scope of it.</summary>
    private static Task<object?> ModulesLeftAsync(Database db, string partition) => ScalarAsync(db, $"""
        select concat_ws(' ',
          'keys=' || (select count(*) from levee_api_key where (scope_key = '{partition}' or starts_with(scope_key, '{partition}:')) and revoked_at is null),
          'clients=' || (select count(*) from levee_registered_client where (scope_key = '{partition}' or starts_with(scope_key, '{partition}:')) and revoked_at is null),
          'invitations=' || (select count(*) from levee_invitation where partition = '{partition}' and state = 'pending' and expires_at > now()),
          'endpoints=' || (select count(*) from levee_webhook_endpoint where (scope = '{partition}' or starts_with(scope, '{partition}:')) and retired_at is null),
          'deliveries=' || (select count(*) from levee_webhook_delivery where (scope = '{partition}' or starts_with(scope, '{partition}:')) and state = 'pending'),
          'inbound=' || (select count(*) from levee_inbound where (starts_with(bound_scope, '{partition}:') or bound_partition = '{partition}' or handed_to = '{partition}') and state = 'pending'))
        """);

    private const string AllLive = "keys=2 clients=2 invitations=1 endpoints=2 deliveries=2 inbound=3";
    private const string NoneLive = "keys=0 clients=0 invitations=0 endpoints=0 deliveries=0 inbound=0";

    [Fact]
    public async Task Each_modules_rows_of_the_partition_end_in_every_scope_and_no_other_partitions()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, ModuleRows(Acme) + ModuleRows(Globex) + ModuleRows("acme2") + $"""
            insert into levee_registered_client (id, client_id, hash, parent, access, issued_by, handed_over_at)
              values (gen_random_uuid(), '{ClientLead}parent-acme', {Hash}, '{Acme}', array['org.read'], 'sam', now());
            insert into levee_invitation (id, partition, address, canonical, declared_roles, invited_by, invited_at, expires_at)
              values (gen_random_uuid(), '{Acme}', 'old@example.test', 'old@example.test', array['reader'], 'ada', now() - interval '9 days', now() - interval '2 days');
            insert into levee_credential_receipt (id, request, kind, scope_key, access, issued_by, redeem_by, ended, ended_at)
              values (gen_random_uuid(), gen_random_uuid(), 'key', '{Acme}', array['ending.read'], 'sam', now() + interval '1 hour', 'redeemed', now()),
                     (gen_random_uuid(), gen_random_uuid(), 'key', '{Acme}:test', array['ending.read'], 'sam', now() - interval '1 minute', null, null);
            insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, payload, max_attempts, state, code, settled_at)
              values (gen_random_uuid(), 'src', 'ns', 'vendor', 'failed-acme', 'c1', 's', '{Acme}', 'p', 5, 'failed', 'inbound.attempts_spent', now());
            """);
        using var host = Build(db);

        var closed = await DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(NoneLive, await ModulesLeftAsync(db, Acme));
        Assert.Equal(AllLive, await ModulesLeftAsync(db, Globex));
        Assert.Equal(AllLive, await ModulesLeftAsync(db, "acme2"));
        // A parent spelled as the partition keeps its client; an invitation past its expiry stays as it's listed, expired.
        Assert.Equal(1L, await ScalarAsync(db, $"select count(*) from levee_registered_client where parent = '{Acme}' and revoked_at is null"));
        Assert.Equal("pending", await ScalarAsync(db, "select state from levee_invitation where canonical = 'old@example.test'"));
        Assert.Equal("revoked:ada", await ScalarAsync(db, $"select state || ':' || ended_by from levee_invitation where partition = '{Acme}' and canonical = 'cy@example.test'"));
        // Ended unsent with the reason recorded, claim-free; the rows kept for their sweeps.
        Assert.Equal("failed:scope.ended:true,failed:scope.ended:true", await ScalarAsync(db, $"""
            select string_agg(state || ':' || last_outcome || ':' || (claim is null and ended_at is not null), ',') from levee_webhook_delivery where scope = '{Acme}' or starts_with(scope, '{Acme}:')
            """));
        Assert.Equal($"refused:scope.ended:{InboundSchema.EndedReason}:true", await ScalarAsync(db, $"""
            select string_agg(distinct state || ':' || code || ':' || reason || ':' || (payload is not null), ',') from levee_inbound where event_key like '%-{Acme}' and event_key <> 'failed-{Acme}'
            """));
        Assert.Equal("failed:true", await ScalarAsync(db, $"select state || ':' || (payload is not null) from levee_inbound where event_key = 'failed-{Acme}'"));
    }

    /// <summary>A key whose partition's spelling holds LIKE's wildcards ends its own rows alone, never a sibling's they'd match.</summary>
    [Fact]
    public async Task A_partition_spelled_with_wildcards_ends_its_own_rows_alone()
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, ModuleRows("a_c%") + ModuleRows("abcd"));

        Assert.Null(await EndBySqlAsync(db.App, "a_c%"));

        Assert.Equal(NoneLive, await ModulesLeftAsync(db, "a_c%"));
        Assert.Equal(AllLive, await ModulesLeftAsync(db, "abcd"));
    }

    [Fact]
    public async Task An_open_credential_receipt_holds_the_ending_until_its_staff_cancel_it()
    {
        var db = await DatabaseAsync();
        var receipt = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, ModuleRows(Acme) + $"""
            insert into levee_credential_receipt (id, request, kind, scope_key, access, issued_by, redeem_by)
              values ('{receipt}', gen_random_uuid(), 'client', '{Acme}:test', array['ending.read'], 'sam', now() + interval '1 hour');
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);

        var held = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
        var heldLeft = await ModulesLeftAsync(db, Acme);
        var heldCore = await LeftAsync(db, Acme);
        await RuntimeAsync(db, $"{AsStaff}; select levee_credential_receipt_cancel('{receipt}')");
        var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);

        Assert.Equal(LeveeErrors.PartitionHeld, held.Error?.Code);
        Assert.Equal($"The partition {Acme} still has 1 credential receipt(s) open for a key or a client in it, which only the staff who asked may cancel, "
            + "so nothing was ended. Fix: they cancel it where they redeem it (the Host's Credentials page), or end the partition once it lapses.", held.Error?.Message);
        Assert.Equal(AllLive, heldLeft);
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", heldCore);
        Assert.True(closed.IsSuccess, closed.Error?.Message);
        Assert.Equal(NoneLive, await ModulesLeftAsync(db, Acme));
    }
}
