using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Every module writer of a partition against its ending, as the runtime role, in each order: one holding the partition first
/// commits and the ending ends what it made; one begun after the ending holds it waits and is refused <c>scope.ended</c>; and
/// each is refused after <c>EndAsync</c> in the ending's own write.
/// </summary>
public sealed partial class PartitionEndingTests
{
    private static string Leads => $"""
        insert into levee_credential_lead (kind, lead, issued) values ('api_key', '{KeyLead}', true), ('registered_client', '{ClientLead}', true)
          on conflict do nothing;
        """;

    /// <summary>Each writer: the settings it runs under, and its write.</summary>
    public static TheoryData<string, bool> Writers => new()
    {
        { "key", true }, { "key", false },
        { "client", true }, { "client", false },
        { "receipt", true }, { "receipt", false },
        { "invitation", true }, { "invitation", false },
        { "subscription", true }, { "subscription", false },
    };

    private static (string Settings, string Write) Writer(string writer) => writer switch
    {
        "key" => (AsStaff, $"select levee_api_key_admin_issue('{Acme}:test', null, gen_random_uuid(), '{KeyLead}', 'raced', {Hash}, array['ending.read'], null)"),
        "client" => (AsStaff, $"select levee_registered_client_admin_issue('{Acme}', null, gen_random_uuid(), '{ClientLead}racedracedracedr', {Hash}, array['ending.read'])"),
        "receipt" => (AsStaff, $"""
            select o_id from levee_credential_receipt_issue(gen_random_uuid(), gen_random_uuid(), 'key', '{Acme}', null, null, array['ending.read'], null,
              null, null, null, null, interval '1 hour')
            """),
        "invitation" => (AsScope(Acme), $"""
            select o_id from levee_invitation_invite(gen_random_uuid(), 'raced@example.test', 'raced@example.test', array['reader'], '{None}'::uuid[], now() + interval '1 day')
            """),
        _ => (AsScope(Acme), "select levee_webhook_subscribe(gen_random_uuid(), 'https://example.test', '\\x01', array['ending.note'])"),
    };

    [Theory]
    [MemberData(nameof(Writers))]
    public async Task A_module_writer_racing_the_ending_commits_first_and_is_ended_or_waits_and_is_refused(string writer, bool endFirst)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, Leads);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var (settings, write) = Writer(writer);

        if (endFirst)
        {
            var gate = Gate();
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme, Gate: gate), new Person("ada"), Ct), Ct);
            await EndingGate.For(gate).Reached.Task.WaitAsync(Patience, Ct);
            await using var writing = await BeginAsync(db.App, "select 1");
            var written = Task.Run(() => writing.RunAsync($"{settings}; {write}"), Ct);
            await WaitingAsync(db);
            EndingGate.For(gate).Released.TrySetResult();

            Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
            Assert.Equal(LeveeSchema.PartitionEndedState, (await Assert.ThrowsAsync<PostgresException>(() => written)).SqlState);
        }
        else
        {
            await using var writing = await BeginAsync(db.App, settings);
            await writing.RunAsync(write);
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
            await PollingAsync(db);
            await writing.CommitAsync();

            var closed = await closing;
            if (writer == "receipt")
            {
                // What the staff asked for, still to redeem, holds it.
                Assert.Equal(LeveeErrors.PartitionHeld, closed.Error?.Code);
                return;
            }
            Assert.True(closed.IsSuccess, closed.Error?.Message);
        }
        Assert.Equal(NoneLive, await ModulesLeftAsync(db, Acme));
        Assert.Equal(0L, await ScalarAsync(db, $"select count(*) from levee_credential_receipt where scope_key = '{Acme}'"));
    }

    /// <summary>
    /// A redemption holding its partition as the ending begins: the ending waits for it, then revokes the key it made; begun after
    /// the ending found the receipt open and refused, the redemption goes on.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_redemption_racing_the_ending_is_waited_for_and_its_key_revoked_or_the_ending_is_held(bool redeemFirst)
    {
        var db = await DatabaseAsync();
        var receipt = Guid.CreateVersion7();
        await OwnerAsync(db.Owner, Leads + $"""
            insert into levee_credential_receipt (id, request, kind, scope_key, access, issued_by, redeem_by)
              values ('{receipt}', gen_random_uuid(), 'key', '{Acme}:test', array['ending.read'], 'sam', now() + interval '1 hour');
            """);
        using var host = Build(db);
        var dispatcher = DispatcherOf(host);
        var take = $"select count(*) from levee_credential_receipt_take('{receipt}')";
        var redeem = $"select levee_credential_receipt_redeem('{receipt}', gen_random_uuid(), '{KeyLead}', 'redeemed', {Hash})";

        if (redeemFirst)
        {
            await using var redeeming = await BeginAsync(db.App, AsStaff);
            Assert.Equal(1L, await redeeming.RunAsync(take));
            Assert.Equal(true, await redeeming.RunAsync(redeem));
            var closing = Task.Run(() => dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
            await PollingAsync(db);
            await redeeming.CommitAsync();

            Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
            Assert.Equal("1:0", await ScalarAsync(db, $"select count(*) || ':' || count(*) filter (where revoked_at is null) from levee_api_key where prefix = 'redeemed'"));
        }
        else
        {
            var closed = await dispatcher.SendAsync(new CloseAccount(Acme), new Person("ada"), Ct);
            await RuntimeAsync(db, $"{AsStaff}; {take}; {redeem}");

            Assert.Equal(LeveeErrors.PartitionHeld, closed.Error?.Code);
            Assert.Equal("1:1", await ScalarAsync(db, $"select count(*) || ':' || count(*) filter (where revoked_at is null) from levee_api_key where prefix = 'redeemed'"));
        }
    }

    /// <summary>
    /// A platform's rotation of a key or a client at the partition, the ending begun between its revoke and its issue: the
    /// revoke held the partition, so the ending waits for the whole write and revokes what it made; no lock cycle.
    /// </summary>
    [Theory]
    [InlineData("key")]
    [InlineData("client")]
    public async Task An_ending_begun_between_a_rotations_revoke_and_its_issue_waits_for_the_rotation(string kind)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, Leads + ModuleRows(Acme));
        using var host = Build(db);
        await using var rotating = await BeginAsync(db.App, AsStaff);
        Assert.Equal(true, await rotating.RunAsync(kind == "key"
            ? $"select levee_api_key_admin_revoke('{Acme}', null, (select id from levee_api_key_admin_list('{Acme}', null) limit 1))"
            : $"select levee_registered_client_admin_revoke('{Acme}', null, (select id from levee_registered_client_admin_list('{Acme}', null) limit 1))"));
        var closing = Task.Run(() => DispatcherOf(host).SendAsync(new CloseAccount(Acme), new Person("ada"), Ct), Ct);
        await PollingAsync(db);
        await rotating.RunAsync(kind == "key"
            ? $"select levee_api_key_admin_issue('{Acme}', null, gen_random_uuid(), '{KeyLead}', 'rotated', {Hash}, array['ending.read'], null)"
            : $"select levee_registered_client_admin_issue('{Acme}', null, gen_random_uuid(), '{ClientLead}rcdrcdrcdrcdrcdr', {Hash}, array['ending.read'])");
        await rotating.CommitAsync();

        Assert.True((await closing).IsSuccess, (await closing).Error?.Message);
        Assert.Equal(NoneLive, await ModulesLeftAsync(db, Acme));
    }

    /// <summary>Each writer of a module's, in the ending's own write after its EndAsync: refused, and the whole write with it.</summary>
    [Theory]
    [InlineData("invitation")]
    [InlineData("slot")]
    [InlineData("key")]
    [InlineData("legacy key")]
    [InlineData("client")]
    [InlineData("legacy client")]
    [InlineData("subscription")]
    [InlineData("webhook replay")]
    [InlineData("inbound replay")]
    public async Task A_module_writer_after_EndAsync_in_the_same_write_is_refused(string writer)
    {
        var db = await DatabaseAsync();
        await OwnerAsync(db.Owner, Leads + ModuleRows(Acme) + $"""
            insert into levee_inbound (id, source, namespace, key_kind, event_key, connection, subject, bound_scope, payload, max_attempts, state, code, settled_at)
              values ('00000000-0000-0000-0000-0000000000e1', 'src', 'ns', 'vendor', 'failed', 'c1', 's', '{Acme}', 'p', 5, 'failed', 'inbound.attempts_spent', now());
            """);
        var write = writer switch
        {
            "invitation" => "select o_id from levee_invitation_invite(gen_random_uuid(), 'late@example.test', 'late@example.test', array['reader'], '{}'::uuid[], now() + interval '1 day')",
            "slot" => "select levee_invitation_slot('late@example.test')",
            "key" => $"select levee_api_key_issue(gen_random_uuid(), '{KeyLead}', 'late', {Hash}, array['ending.read'], null, null)",
            "legacy key" => $"select levee_api_key_issue(gen_random_uuid(), '{KeyLead}', 'late', {Hash}, array['ending.read'], null)",
            "client" => $"select levee_registered_client_issue(gen_random_uuid(), '{ClientLead}latelatelatelate', {Hash}, array['ending.read'], true)",
            "legacy client" => $"select levee_registered_client_issue(gen_random_uuid(), '{ClientLead}latelatelatelate', {Hash}, array['ending.read'])",
            "subscription" => "select levee_webhook_subscribe(gen_random_uuid(), 'https://example.test', '\\x01', array['ending.note'])",
            "webhook replay" => $"select levee_webhook_replay((select id from levee_webhook_deliveries((select id from levee_webhook_list() limit 1)) limit 1))",
            _ => "select levee_inbound_replay('00000000-0000-0000-0000-0000000000e1', 'public.levee_inbound'::regclass, '{}'::jsonb)",
        };

        var refused = await Assert.ThrowsAsync<PostgresException>(() => EndBySqlAsync(db.App, Acme, write));

        Assert.Equal(LeveeSchema.PartitionEndedState, refused.SqlState);
        Assert.Equal(AllLive, await ModulesLeftAsync(db, Acme));
        Assert.Equal("members=2 ended=0 notes=2 kept=1 removed=1 held=4 plan=1 profiles=1 addresses=1", await LeftAsync(db, Acme));
    }
}
