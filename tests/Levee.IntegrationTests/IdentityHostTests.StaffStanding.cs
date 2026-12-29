using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What a call spending under staff standing holds, and in which order, against revocations, the clock and the calls it sends:
/// a call is kept for approval, spends an approval, or is refused, each with what it stands on held, its clock read after the
/// last wait, and nothing it or a call it sends does waits without end on what another holds.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly IReadOnlySet<string> OpsWrite = new HashSet<string>(["ops.read", "ops.write"], StringComparer.Ordinal);

    /// <summary>A client kim connected, as its token's delegate is made, bound to <paramref name="connection"/>.</summary>
    private static StaffConnection Connected(string subject, StaffConsent connection)
    {
        var caller = new StaffConnection(subject, ClientId, OpsWrite);
        StaffDelegation.Keep(caller, connection);
        return caller;
    }

    /// <summary>A staff member connected through the example connector: their subject, grant and connection.</summary>
    private async Task<(string Subject, Guid Grant, StaffConsent Connection)> StaffConnectedAsync(WebApplication app, HttpClient http, string email, string password)
    {
        var (subject, grant) = await StaffAsync(app, email, password);
        await StaffConnectAsync(http, email, password, "ops.read ops.write", "ops.read", "ops.write");
        return (subject, grant, await StaffConsentAsync(app, subject, grant));
    }

    /// <summary>The call refused for approval, approved as its staff member approves it on the page.</summary>
    private static async Task ApprovedAsync<T>(WebApplication app, Database db, IOperation<T> call, Principal caller)
    {
        var refused = await app.Services.GetRequiredService<Dispatcher>().SendAsync(call, caller, Ct);
        Assert.Equal(LeveeErrors.ApprovalRequired, refused.Error?.Code);
        var receipt = System.Text.RegularExpressions.Regex.Match(refused.Error!.Message, "receipt is ([0-9a-f]{32})").Groups[1].Value;
        Assert.Equal(1L, await OwnerScalarAsync(db, $"with a as (update levee_staff_approval set approved_at = now() where id = '{Guid.ParseExact(receipt, "N")}' returning 1) select count(*) from a"));
    }

    /// <summary>An owner's transaction, open until disposed, having run <paramref name="sql"/>: what it locks stays locked until then.</summary>
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> LockingAsync(Database db, string sql, params object[] values)
    {
        var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var locking = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
        {
            locking.Parameters.Add(new() { Value = value });
        }
        await locking.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    /// <summary>Until a statement whose text holds <paramref name="query"/> waits on a lock, or <paramref name="done"/> ends without waiting.</summary>
    private static async Task LockWaitedAsync(string owner, string query, Task done)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!done.IsCompleted && DateTime.UtcNow < deadline)
        {
            await using var waiting = new NpgsqlCommand(
                "select exists (select from pg_stat_activity where wait_event_type = 'Lock' and position($1 in query) > 0 and pid <> pg_backend_pid())", connection);
            waiting.Parameters.Add(new() { Value = query });
            if ((bool)(await waiting.ExecuteScalarAsync(Ct))!)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        // Done without waiting: what the caller asserts next tells which. Neither done nor seen waiting is the test's own failure.
        Assert.True(done.IsCompleted, $"No statement holding {query} was seen waiting on a lock.");
    }

    private static Task<bool> RevokingConsentAsync(WebApplication app, string subject, StaffConsent connection) => Task.Run(async () =>
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ConsentList>().RevokeAsync(subject, Guid.Parse(connection.Consent), Ct);
    }, Ct);

    /// <summary>
    /// A destructive call through a connection is kept for approval with its consent and grant held until it's kept: a revocation
    /// of either, sent as it's being kept, commits after it.
    /// </summary>
    [Fact]
    public async Task A_call_kept_for_approval_holds_its_connection_until_kept_and_a_revocation_of_its_consent_or_grant_waits_for_it()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-301");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        // Every approval's write waits: the call is being kept, its holds taken.
        var (owner, barrier) = await LockingAsync(db, "lock table levee_staff_approval in share mode");
        var asking = dispatcher.SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), Connected(kim, connection), Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_approval_keep", asking);
        var consentRevoking = RevokingConsentAsync(app, kim, connection);
        var grantRevoking = dispatcher.SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct);
        await ConnectionEndWaitedAsync(db.Owner, consentRevoking);
        await LockWaitedAsync(db.Owner, "levee_staff_revoke", grantRevoking);
        var consentWaited = !consentRevoking.IsCompleted;
        var grantWaited = !grantRevoking.IsCompleted;
        await barrier.RollbackAsync(Ct);
        await owner.DisposeAsync();
        var asked = await asking;

        Assert.True(consentWaited);
        Assert.True(grantWaited);
        Assert.Equal(LeveeErrors.ApprovalRequired, asked.Error?.Code);
        Assert.Matches("receipt is [0-9a-f]{32}", asked.Error!.Message);
        Assert.True(await consentRevoking);
        Assert.True((await grantRevoking).Value);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>
    /// A staff member's own session's destructive call is kept with one live grant of theirs held until it's kept, the oldest: a
    /// revocation of it commits after, or, committed first, keeps nothing; another grant of theirs is revoked meanwhile.
    /// </summary>
    [Fact]
    public async Task A_sessions_call_kept_for_approval_holds_its_grant_until_kept_and_one_revoked_first_is_kept_for_no_one()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-302");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var domain = (await dispatcher.SendAsync(new GrantStaffDomain("example.test"), PlatformAdmin, Ct)).Value.Id;

        var (owner, barrier) = await LockingAsync(db, "lock table levee_staff_approval in share mode");
        var asking = dispatcher.SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), new StaffMember(kim, "session-1"), Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_approval_keep", asking);
        var otherRevoked = await dispatcher.SendAsync(new RevokeStaff(domain), PlatformAdmin, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var revoking = dispatcher.SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_revoke", revoking);
        var waited = !revoking.IsCompleted;
        await barrier.RollbackAsync(Ct);
        await owner.DisposeAsync();
        var asked = await asking;
        await revoking;
        var afterRevocation = await dispatcher.SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), new StaffMember(kim, "session-1"), Ct);

        Assert.True(otherRevoked.Value);
        Assert.True(waited);
        Assert.Matches("receipt is [0-9a-f]{32}", asked.Error!.Message);
        Assert.Equal(LeveeErrors.ApprovalRequired, afterRevocation.Error?.Code);
        Assert.DoesNotMatch("receipt is", afterRevocation.Error!.Message);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>The approvals Levee.Identity composes, its keeping of a refused call held at a gate the test opens.</summary>
    private sealed class GatedApprovals(IApprovals inner, TaskCompletionSource entered, Task open) : IApprovals
    {
        public Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct) => inner.ConsumeAsync(asked, ct);

        public bool Stands(ApprovalAsked asked) => inner.Stands(asked);

        public async Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct)
        {
            entered.TrySetResult();
            await open;
            return await inner.PendingAsync(asked, ct);
        }
    }

    /// <summary>
    /// A connection revoked once its call was refused for approval, before it's kept: answered as its revoked credential is, and
    /// nothing kept for anyone to approve.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_revoked_after_its_call_is_refused_and_before_it_is_kept_keeps_nothing(bool consent)
    {
        var db = await DatabaseAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StaffConnectorsHostAsync(db, services: s =>
            s.AddScoped<IApprovals>(p => new GatedApprovals(ActivatorUtilities.CreateInstance<StaffApprovals>(p), entered, open.Task)));
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-303");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        var asking = dispatcher.SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), Connected(kim, connection), Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        var revoked = consent ? await RevokingConsentAsync(app, kim, connection) : (await dispatcher.SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct)).Value;
        open.SetResult();
        var asked = await asking;

        Assert.True(revoked);
        Assert.Equal(LeveeErrors.Unauthenticated, asked.Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>
    /// A refused call whose keeping waits on a revocation in flight of its connection: the revocation commits first, and nothing
    /// is kept, the call answered as its revoked credential is.
    /// </summary>
    [Fact]
    public async Task A_call_whose_keeping_waits_on_its_connections_revocation_keeps_nothing_once_it_commits()
    {
        var db = await DatabaseAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StaffConnectorsHostAsync(db, services: s =>
            s.AddScoped<IApprovals>(p => new GatedApprovals(ActivatorUtilities.CreateInstance<StaffApprovals>(p), entered, open.Task)));
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-314");

        var asking = app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), Connected(kim, connection), Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        var (owner, revoking) = await LockingAsync(db, "update levee_staff_connection set revoked_at = now() where consent = $1", connection.Consent);
        open.SetResult();
        await ConnectionEndWaitedAsync(db.Owner, asking);
        var waited = !asking.IsCompleted;
        await revoking.CommitAsync(Ct);
        await owner.DisposeAsync();
        var asked = await asking.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(waited);
        Assert.Equal(LeveeErrors.Unauthenticated, asked.Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>A connection whose deadline passes as its refused call waits to be kept keeps nothing: its clock is read once it's kept.</summary>
    [Fact]
    public async Task A_connection_whose_deadline_passes_while_its_call_waits_to_be_kept_keeps_nothing()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-304");

        var (owner, barrier) = await LockingAsync(db, "lock table levee_staff_approval in share mode");
        var asking = app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsForget(Guid.NewGuid().ToString("N")), Connected(kim, connection), Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_approval_keep", asking);
        clock.Advance(TimeSpan.FromDays(400));
        await barrier.RollbackAsync(Ct);
        await owner.DisposeAsync();
        var asked = await asking;

        Assert.Equal(LeveeErrors.Unauthenticated, asked.Error?.Code);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>
    /// An approved call whose spend waits on its grant (a revocation in flight, rolled back) while its connection's deadline
    /// passes runs nothing: its clock is read once the grant is held.
    /// </summary>
    [Fact]
    public async Task A_connection_whose_deadline_passes_while_its_spend_waits_on_its_grant_runs_nothing()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-305");
        var note = Guid.NewGuid().ToString("N");
        await ApprovedAsync(app, db, new OpsForget(note), Connected(kim, connection));

        var (owner, revoking) = await LockingAsync(db, "select 1 from levee_staff where id = $1 for update", grant);
        var calling = app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsForget(note), Connected(kim, connection), Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_connection_hold", calling);
        clock.Advance(TimeSpan.FromDays(400));
        await revoking.RollbackAsync(Ct);
        await owner.DisposeAsync();
        var called = await calling;

        Assert.Equal(LeveeErrors.Unauthenticated, called.Error?.Code);
        Assert.DoesNotContain(note, OpsForgetHandler.Ran);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where approved_at is not null and spent_at is null"));
    }

    /// <summary>
    /// Holding a connection whose grant's row a revocation in flight holds (then rolled back) while its deadline passes: not held,
    /// since its clock is read once the grant is.
    /// </summary>
    [Fact]
    public async Task A_connection_held_as_its_deadline_passes_while_its_grant_is_waited_on_is_not_held()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-315");

        var (owner, revoking) = await LockingAsync(db, "select 1 from levee_staff where id = $1 for update", grant);
        var holding = HeldInCallAsync(app, kim, connection, Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_connection_hold", holding);
        clock.Advance(TimeSpan.FromDays(400));
        await revoking.RollbackAsync(Ct);
        await owner.DisposeAsync();

        Assert.False(await holding);
    }

    /// <summary>
    /// An approved call whose spend waits (on the approvals' table) past its connection's deadline, its holds taken before it,
    /// runs nothing and keeps its approval: what it stands on is read again as its handler starts.
    /// </summary>
    [Fact]
    public async Task A_connection_whose_deadline_passes_after_its_holds_and_before_its_handler_runs_nothing_and_keeps_its_approval()
    {
        var db = await DatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await StaffConnectorsHostAsync(db, services: s => s.AddSingleton<TimeProvider>(clock));
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-306");
        var note = Guid.NewGuid().ToString("N");
        await ApprovedAsync(app, db, new OpsForget(note), Connected(kim, connection));

        var (owner, barrier) = await LockingAsync(db, "lock table levee_staff_approval in exclusive mode");
        var calling = app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsForget(note), Connected(kim, connection), Ct);
        await LockWaitedAsync(db.Owner, "levee_staff_approval_take", calling);
        clock.Advance(TimeSpan.FromDays(400));
        await barrier.RollbackAsync(Ct);
        await owner.DisposeAsync();
        var called = await calling;

        Assert.Equal(LeveeErrors.Unauthenticated, called.Error?.Code);
        Assert.DoesNotContain(note, OpsForgetHandler.Ran);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where approved_at is not null and spent_at is null"));
    }

    /// <summary>
    /// A destructive call whose handler sends a call revoking the very grant it spends under: the sent call is refused at once, as
    /// held, nothing revoked; the sender goes on and commits.
    /// </summary>
    [Fact]
    public async Task A_call_sent_to_revoke_the_grant_its_sender_spends_under_is_refused_at_once_and_the_sender_commits()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-307");
        await ApprovedAsync(app, db, new OpsDropGrant(grant), Connected(kim, connection));

        var called = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsDropGrant(grant), Connected(kim, connection), Ct)
            .WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Refused as held, never waited out into store.contention.
        Assert.True(called.IsSuccess, called.Error?.Message);
        Assert.Equal(LeveeErrors.Conflict, called.Value);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_staff where id = '{grant}' and revoked_at is null"));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where spent_at is not null"));
    }

    /// <summary>
    /// A destructive call whose handler sends the person's own revocation of the consent it spends under: refused at once, as
    /// held, nothing revoked; the sender goes on and commits.
    /// </summary>
    [Fact]
    public async Task A_call_sent_to_revoke_the_consent_its_sender_spends_under_is_refused_at_once_and_the_sender_commits()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-308");
        var consent = Guid.Parse(connection.Consent);
        await ApprovedAsync(app, db, new OpsDropConsent(consent), Connected(kim, connection));

        var called = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsDropConsent(consent), Connected(kim, connection), Ct)
            .WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(called.IsSuccess, called.Error?.Message);
        Assert.Equal(LeveeErrors.Conflict, called.Value);
        Assert.Equal(true, await OwnerScalarAsync(db, $"""select "Status" = 'valid' from identity."OpenIddictAuthorizations" where "Id" = '{consent}'"""));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where spent_at is not null"));
    }

    /// <summary>
    /// A person's revocation of a consent another call holds, sent as a call of its own, waits a bounded while and is refused, as
    /// held: the holder may be waiting on what the revoking call holds, where Postgres sees no cycle. The holder goes on.
    /// </summary>
    [Fact]
    public async Task A_consent_revoked_from_a_call_while_another_call_holds_it_is_refused_after_a_bounded_wait()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-309");

        Result<bool>? revoked = null;
        var held = await HeldInCallAsync(app, kim, connection, Ct, async () =>
            revoked = await Task.Run(() => app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeConsent(Guid.Parse(connection.Consent)), new Person(kim), Ct), Ct)
                .WaitAsync(TimeSpan.FromSeconds(30), Ct));

        Assert.True(held);
        Assert.Equal(LeveeErrors.Conflict, revoked?.Error?.Code);
        Assert.Equal(true, await OwnerScalarAsync(db, $"""select "Status" = 'valid' from identity."OpenIddictAuthorizations" where "Id" = '{connection.Consent}'"""));
    }

    /// <summary>
    /// With an identity pool of two, a reconnection holds the one admission while it waits for the row a call holds, and that
    /// call's handler sends the person's revocation of its own consent: refused at once, as held, never waiting on the
    /// admission, where Postgres sees no cycle. The call commits and the reconnection goes on.
    /// </summary>
    [Fact]
    public async Task A_call_sent_to_revoke_its_senders_consent_while_a_reconnection_holds_the_one_admission_is_refused_at_once()
    {
        var db = await DatabaseAsync();
        var spending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var spend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gated = false;
        await using var app = await StaffConnectorsHostAsync(db, services: s =>
        {
            PoolOfTwo(s);
            NoHostedSweep(s);
            s.AddScoped<IApprovals>(p => new GatedSpends(ActivatorUtilities.CreateInstance<StaffApprovals>(p), async () =>
            {
                if (Volatile.Read(ref gated))
                {
                    spending.TrySetResult();
                    await spend.Task;
                }
            }));
        });
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-321");
        var consent = Guid.Parse(connection.Consent);
        await ApprovedAsync(app, db, new OpsDropConsent(consent), Connected(kim, connection));

        Volatile.Write(ref gated, true);
        var called = app.Services.GetRequiredService<Dispatcher>().SendAsync(new OpsDropConsent(consent), Connected(kim, connection), Ct);
        await spending.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        using var browser = Connector(app);
        var reconnecting = StaffConnectAsync(browser, "kim.ops@example.test", "Correct-horse-321", "ops.read ops.write", "ops.read", "ops.write");
        await LockWaitedAsync(db.Owner, "levee_staff_connection", reconnecting);
        var reconnectionWaited = !reconnecting.IsCompleted;
        spend.SetResult();
        var answered = await called.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await reconnecting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(reconnectionWaited);
        Assert.True(answered.IsSuccess, answered.Error?.Message);
        Assert.Equal(LeveeErrors.Conflict, answered.Value);
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval where spent_at is not null"));
    }

    /// <summary>
    /// The approvals Levee.Identity composes, each spend first passing <paramref name="spending"/>: a call spending an approval
    /// already holds its connection's row.
    /// </summary>
    private sealed class GatedSpends(IApprovals inner, Func<Task> spending) : IApprovals
    {
        public async Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct)
        {
            await spending();
            return await inner.ConsumeAsync(asked, ct);
        }

        public bool Stands(ApprovalAsked asked) => inner.Stands(asked);

        public Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct) => inner.PendingAsync(asked, ct);
    }

    /// <summary>
    /// A call holding its connection that then waits on a row a revocation holds, the revocation waiting on the connection: one
    /// lock domain, so Postgres sees the cycle and ends one of them, rather than both waiting for good.
    /// </summary>
    [Fact]
    public async Task A_call_holding_its_connection_and_a_revocation_waiting_on_each_other_is_a_deadlock_Postgres_ends()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-310");
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var revoking = await owner.BeginTransactionAsync(Ct);
        await using (var other = new NpgsqlCommand("select pg_advisory_xact_lock(310)", owner, revoking))
        {
            await other.ExecuteNonQueryAsync(Ct);
        }

        Task? ending = null;
        var holding = app.Services.GetRequiredService<Dispatcher>().InUnitAsync(new WorkScope(null, ReadOnly: false), new SystemPrincipal(kim), "a call holding its connection",
            async (call, token) =>
            {
                Assert.True(await call.GetRequiredService<IStaffStanding>().HoldsAsync(kim, connection, token));
                // Held: the revocation ends the connection, waiting on this call, which then waits on what the revocation holds.
                ending = Task.Run(async () =>
                {
                    await using var end = new NpgsqlCommand("update levee_staff_connection set revoked_at = now() where consent = $1", owner, revoking);
                    end.Parameters.Add(new() { Value = connection.Consent });
                    await end.ExecuteNonQueryAsync(Ct);
                }, Ct);
                await ConnectionEndWaitedAsync(db.Owner, ending);
                var (held, transaction) = call.GetRequiredService<IAmbientTransaction>().Current!.Value;
                await using var wait = held.CreateCommand();
                wait.Transaction = transaction;
                wait.CommandText = "select pg_advisory_xact_lock(310)";
                await wait.ExecuteNonQueryAsync(token);
                return true;
            }, Ct);
        var outcomes = await Task.WhenAll(Outcome(holding), Outcome(Task.Run(async () =>
        {
            while (ending is null)
            {
                await Task.Delay(50, Ct);
            }
            await ending;
        }, Ct))).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Contains(PostgresErrorCodes.DeadlockDetected, outcomes);

        static async Task<string?> Outcome(Task task)
        {
            try
            {
                await task;
                return null;
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }
    }

    /// <summary>
    /// A call its sender sent under the sender's consent, still running once the sender has ended, keeps the consent held: a
    /// revocation waits for it too.
    /// </summary>
    [Fact]
    public async Task A_call_sent_under_its_senders_consent_keeps_it_held_once_the_sender_has_ended()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-311");
        var catalog = app.Services.GetRequiredService<OperationCatalog>();
        var outer = new OperationContext(new StaffConnection(kim, ClientId, OpsWrite), catalog.Find(typeof(OpsForget))!, new WorkScope(null, ReadOnly: false), DateTimeOffset.UtcNow);
        var sent = new OperationContext(outer.Principal, outer.Descriptor, outer.Scope, DateTimeOffset.UtcNow) { SentBy = outer };
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<bool>? child = null;
        var outerHeld = await HeldInCallAsync(app, kim, connection, Ct, async () =>
        {
            child = HeldInCallAsync(app, kim, connection, Ct, async () =>
            {
                holding.SetResult();
                await release.Task;
            }, sent);
            await holding.Task;
        }, outer);
        var revoking = RevokingConsentAsync(app, kim, connection);
        await ConnectionEndWaitedAsync(db.Owner, revoking);
        var waited = !revoking.IsCompleted;
        release.SetResult();

        Assert.True(outerHeld);
        Assert.True(await child!);
        Assert.True(waited);
        Assert.True(await revoking);
    }

    /// <summary>
    /// With every identity connection taken, a call holding its connection, and calls sent from inside it keeping theirs for
    /// approval, through the same connection and another, take none: what they stand on is held in their own transactions.
    /// </summary>
    [Fact]
    public async Task Calls_spending_under_staff_connections_take_no_identity_connection()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.Staff(), staff: true, staffAccess: OpsWords,
            settings: IdentityCeiling(4), services: NoHostedSweep);
        using var http = Connector(app);
        var (kim, _, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-312");
        using var leesBrowser = Connector(app);
        var (lee, _, lees) = await StaffConnectedAsync(app, leesBrowser, "lee.ops@example.test", "Correct-horse-313");
        var identity = app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        var forget = app.Services.GetRequiredService<OperationCatalog>().Find(typeof(OpsForget))!;
        var outer = new OperationContext(Connected(kim, connection), forget, new WorkScope(null, ReadOnly: false), DateTimeOffset.UtcNow);
        ApprovalAsked Asked(Principal caller) => new(caller, forget, new WorkScope(null, ReadOnly: false), "{\"note\":\"n\",\"weight\":0}", Guid.NewGuid().ToString("N"))
        {
            SentBy = outer,
        };

        var busy = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                busy.Add(await identity.OpenConnectionAsync(Ct));
            }
            ApprovalPending? kims = null;
            ApprovalPending? lees2 = null;
            var outerHeld = await HeldInCallAsync(app, kim, connection, Ct, async () =>
            {
                using var scope = app.Services.CreateScope();
                var approvals = scope.ServiceProvider.GetRequiredService<IApprovals>();
                kims = await approvals.PendingAsync(Asked(Connected(kim, connection)), Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
                lees2 = await approvals.PendingAsync(Asked(Connected(lee, lees)), Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
            }, outer);

            Assert.True(outerHeld);
            Assert.IsType<ApprovalPending.Kept>(kims);
            Assert.IsType<ApprovalPending.Kept>(lees2);
        }
        finally
        {
            foreach (var taken in busy)
            {
                await taken.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A connection's row ended before it's kept (its consent revoked as it was made) is never kept after: holding it finds nothing.
    /// </summary>
    [Fact]
    public async Task A_connection_ended_before_it_is_kept_is_never_kept_after()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-317");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var consent = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;

        var ended = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), new SystemPrincipal(StaffText.Matcher), "an end",
            (unit, token) => unit.GetRequiredService<PostgresStaffConnections>().EndAsync(consent, null, token), Ct);
        await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), new SystemPrincipal(StaffText.Matcher), "a keeping", async (unit, token) =>
        {
            await unit.GetRequiredService<PostgresStaffConnections>().KeepAsync(consent, kim, ClientId, grant, Mcp, now, now.AddHours(1), TimeSpan.FromHours(1), false, token);
            return true;
        }, Ct);
        var held = await HeldInCallAsync(app, kim, new StaffConsent(consent, grant, Mcp, ClientId), Ct);

        Assert.True(ended);
        Assert.False(held);
    }

    /// <summary>
    /// A connection whose row has ended is refused as its token is next used, whatever the identity provider's authorization still
    /// says (its revocation there failed after the row ended).
    /// </summary>
    [Fact]
    public async Task A_connection_whose_row_has_ended_is_refused_as_its_token_is_used_though_its_authorization_still_holds()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-318");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-318", "ops.read", "ops.read")).GetProperty("access_token").GetString();
        var connection = await StaffConsentAsync(app, kim, grant);

        var before = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);
        await OwnerScalarAsync(db, $"with e as (update levee_staff_connection set revoked_at = now() where consent = '{connection.Consent}' returning 1) select count(*) from e");
        var after = await McpAsync(http, "tools/call", Call("identity_ops_look", new { }), token);

        Assert.False(Failed(before.Body), before.Body.ToString());
        Assert.Equal(true, await OwnerScalarAsync(db, $"""select "Status" = 'valid' from identity."OpenIddictAuthorizations" where "Id" = '{connection.Consent}'"""));
        Assert.Equal(HttpStatusCode.Unauthorized, after.Status);
    }

    /// <summary>A connection's refresh token revoked by its client ends the connection's row with its authorization.</summary>
    [Fact]
    public async Task A_connections_refresh_token_revoked_by_its_client_ends_its_row()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db, s => s.Refreshes(TimeSpan.FromHours(3)));
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-319");
        var connected = await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-319", "ops.read offline_access", "ops.read");
        var connection = await StaffConsentAsync(app, kim, grant);

        using var revoked = await http.PostAsync("connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId, ["token"] = connected.GetProperty("refresh_token").GetString()!, ["token_type_hint"] = "refresh_token",
        }), Ct);

        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_staff_connection where consent = '{connection.Consent}' and revoked_at is not null"));
        Assert.False(await HeldInCallAsync(app, kim, connection, Ct));
    }

    /// <summary>
    /// The sweep forgetting a client no one has used ends its staff connections' rows first, under the turn connections to it are
    /// made under, taken on the sweep's own connection: with an identity pool of two, it completes.
    /// </summary>
    [Fact]
    public async Task The_sweep_forgetting_an_unused_client_ends_its_staff_connections_with_a_pool_of_two()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db, services: s =>
        {
            PoolOfTwo(s);
            NoHostedSweep(s);
        });
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-320");
        await OwnerScalarAsync(db, $"""
            with aged as (update identity.levee_third_party_clients set used_at = now() - interval '400 days', created_at = now() - interval '400 days'
              where client_id = '{ClientId}' returning 1) select count(*) from aged
            """);

        var swept = await ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services).SweepAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(swept);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_staff_connection where consent = '{connection.Consent}' and revoked_at is not null"));
        Assert.False(await HeldInCallAsync(app, kim, connection, Ct));
    }

    /// <summary>
    /// An ordinary write through a connection holds its standing to its commit: a revocation of its consent or grant sent as it
    /// runs commits after its write, and one committed first refuses it, nothing written.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ordinary_write_through_a_connection_commits_before_its_revocation_or_is_refused_by_it(bool consent)
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant, connection) = await StaffConnectedAsync(app, http, "kim.ops@example.test", "Correct-horse-323");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var note = Guid.NewGuid().ToString("N");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OpsChangeHandler.Held[note] = (entered, released.Task);

        // Running first: the revocation waits for its commit.
        var writing = dispatcher.SendAsync(new OpsChange(note), Connected(kim, connection), Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Task revoking = consent ? RevokingConsentAsync(app, kim, connection) : dispatcher.SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct);
        if (consent)
        {
            await ConnectionEndWaitedAsync(db.Owner, revoking);
        }
        else
        {
            await LockWaitedAsync(db.Owner, "levee_staff_revoke", revoking);
        }
        var waited = !revoking.IsCompleted;
        released.SetResult();
        var written = await writing;
        await revoking;
        // Revoked first: the next write is refused.
        var after = await dispatcher.SendAsync(new OpsChange(Guid.NewGuid().ToString("N")), Connected(kim, connection), Ct);

        Assert.True(waited);
        Assert.True(written.IsSuccess, written.Error?.Message);
        Assert.Equal(LeveeErrors.Unauthenticated, after.Error?.Code);
    }
}
