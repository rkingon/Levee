using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// What a call spending under a staff connection (an approval's, a credential's receipt's) holds to its commit: the consent, on
/// one of the identity login's connections and read there, and the grant, in the call's own transaction; a call its handler sends
/// under the same connection reads its sender's hold.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>
    /// Whether a call of <paramref name="subject"/>'s spending under <paramref name="connection"/> holds it, asked in that call's
    /// own unit as its own subject, <paramref name="context"/> its operation where given; <paramref name="whileHeld"/> runs before
    /// the call commits.
    /// </summary>
    private static Task<bool> HeldInCallAsync(WebApplication app, string subject, StaffConsent connection, CancellationToken ct, Func<Task>? whileHeld = null,
        OperationContext? context = null) =>
        app.Services.GetRequiredService<Dispatcher>().InUnitAsync(new WorkScope(null, ReadOnly: false), new SystemPrincipal(subject), "a call spending under a staff connection",
            async (call, token) =>
            {
                if (context is not null)
                {
                    call.GetRequiredService<CurrentOperation>().Context = context;
                }
                var held = await call.GetRequiredService<IStaffStanding>().HoldsAsync(subject, connection, token);
                if (whileHeld is not null)
                {
                    await whileHeld();
                }
                return held;
            }, ct);

    [Fact]
    public async Task A_grant_revocation_commits_before_a_call_spending_under_its_connection_reads_it_or_after_that_call_never_between()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-91");
        await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-91", "ops.read", "ops.read");
        var connection = await StaffConsentAsync(app, kim, grant);

        // Held by a call first: the revocation waits for the call to commit.
        var revokedDuringCall = true;
        Task<Result<bool>>? revoking = null;
        var heldFirst = await HeldInCallAsync(app, kim, connection, Ct, async () =>
        {
            revoking = app.Services.GetRequiredService<Dispatcher>().SendAsync(new RevokeStaff(grant), PlatformAdmin, Ct);
            await StaffGrantWaitedAsync(db.Owner, revoking);
            revokedDuringCall = revoking.IsCompleted;
        });
        var revokedAfterCall = await revoking!;

        // Revoked first, not yet committed: the call waits for it, then finds the grant gone.
        var (lee, leesGrant) = await StaffAsync(app, "lee.ops@example.test", "Correct-horse-92");
        using var leesBrowser = Connector(app);
        await StaffConnectAsync(leesBrowser, "lee.ops@example.test", "Correct-horse-92", "ops.read", "ops.read");
        var lees = await StaffConsentAsync(app, lee, leesGrant);
        await using var platform = new NpgsqlConnection(db.Owner);
        await platform.OpenAsync(Ct);
        await using var revokingFirst = await platform.BeginTransactionAsync(Ct);
        await using (var revoke = new NpgsqlCommand(
            $"select set_config('levee.platform', 'on', true), set_config('levee.subject', 'platform-admin', true), levee_staff_revoke('{leesGrant}')", platform, revokingFirst))
        {
            await revoke.ExecuteNonQueryAsync(Ct);
        }
        var holding = HeldInCallAsync(app, lee, lees, Ct);
        await StaffGrantWaitedAsync(db.Owner, holding);
        await revokingFirst.CommitAsync(Ct);
        var heldAfterRevocation = await holding;

        Assert.True(heldFirst);
        Assert.False(revokedDuringCall);
        Assert.True(revokedAfterCall.Value);
        Assert.False(heldAfterRevocation);
    }

    /// <summary>
    /// At the identity login's least ceiling, its other connections taken and all but one admission: a call holding its
    /// connection's consent reads it on the connection it holds it on, and a call its handler sends under the same connection
    /// reads its sender's hold, with a revocation of the consent waiting on both. Neither waits on the pool or an admission.
    /// </summary>
    [Fact]
    public async Task A_call_holding_its_connection_and_a_call_it_sends_under_the_same_take_one_identity_connection_between_them()
    {
        var db = await DatabaseAsync();
        await using var app = await ThirdPartyHostAsync(db, methods: m => Decided(m.Passwords()), clients: t => t.StaffAhead(), staff: true, staffAccess: OpsWords,
            settings: IdentityCeiling(4), services: NoHostedSweep);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-93");
        await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-93", "ops.read", "ops.read");
        var connection = await StaffConsentAsync(app, kim, grant);
        var held = app.Services.GetRequiredService<HeldConnections>();
        var identity = app.Services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        var catalog = app.Services.GetRequiredService<OperationCatalog>();
        var outer = new OperationContext(new StaffConnection(kim, ClientId, new HashSet<string> { "ops.read" }), catalog.Find(typeof(OpsForget))!,
            new WorkScope(null, ReadOnly: false), DateTimeOffset.UtcNow);
        var sent = new OperationContext(outer.Principal, outer.Descriptor, outer.Scope, DateTimeOffset.UtcNow) { SentBy = outer };
        // What else holds the login: every admission but one, and every connection but one.
        await using var other = await held.AdmitAsync(Ct);
        Assert.Equal(2, held.Capacity);
        var busy = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < 2; i++)
            {
                busy.Add(await identity.OpenConnectionAsync(Ct));
            }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));

            Task<bool>? revoking = null;
            var sentHeld = false;
            var outerHeld = await HeldInCallAsync(app, kim, connection, limit.Token, async () =>
            {
                // A revocation waits on the hold, on the connection a busy one gives back.
                await busy[0].DisposeAsync();
                revoking = Task.Run(async () =>
                {
                    using var scope = app.Services.CreateScope();
                    return await scope.ServiceProvider.GetRequiredService<ConsentList>().RevokeAsync(kim, Guid.Parse(connection.Consent), Ct);
                }, Ct);
                await AuthorizationWaitedAsync(db.Owner, revoking);
                sentHeld = await HeldInCallAsync(app, kim, connection, limit.Token, context: sent);
            }, outer);
            var revoked = await revoking!;

            Assert.True(outerHeld);
            Assert.True(sentHeld);
            Assert.True(revoked);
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
    /// A connection revoked as a destructive call comes through it, the revocation committed once the call's spend waits on it:
    /// the call is answered as its revoked credential is, and nothing is kept for its staff member to approve.
    /// </summary>
    [Fact]
    public async Task A_destructive_call_whose_connection_is_revoked_before_its_spend_reads_it_is_unauthenticated_and_keeps_nothing_to_approve()
    {
        var db = await DatabaseAsync();
        await using var app = await StaffConnectorsHostAsync(db);
        using var http = Connector(app);
        var (kim, grant) = await StaffAsync(app, "kim.ops@example.test", "Correct-horse-94");
        var token = (await StaffConnectAsync(http, "kim.ops@example.test", "Correct-horse-94", "ops.read ops.write", "ops.read", "ops.write"))
            .GetProperty("access_token").GetString();
        var connection = await StaffConsentAsync(app, kim, grant);

        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var revoking = await owner.BeginTransactionAsync(Ct);
        await using (var revoke = new NpgsqlCommand("""update identity."OpenIddictAuthorizations" set "Status" = 'revoked' where "Id" = $1""", owner, revoking))
        {
            revoke.Parameters.Add(new() { Value = connection.Consent });
            await revoke.ExecuteNonQueryAsync(Ct);
        }
        var call = McpAsync(http, "tools/call", Call("identity_ops_forget", new { note = "revoked" }), token);
        await AuthorizationWaitedAsync(db.Owner, call);
        await revoking.CommitAsync(Ct);
        var answered = await call;

        Assert.True(Failed(answered.Body), answered.Body.ToString());
        Assert.Contains("unauthenticated", Tool(answered.Body), StringComparison.Ordinal);
        Assert.DoesNotContain("approval.required", Tool(answered.Body), StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>Until a statement on the platform's staff grants waits on a lock another transaction holds, or <paramref name="done"/> ends without waiting.</summary>
    private static async Task StaffGrantWaitedAsync(string owner, Task done)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!done.IsCompleted && DateTime.UtcNow < deadline)
        {
            await using var waiting = new NpgsqlCommand(
                """select exists (select from pg_stat_activity where wait_event_type = 'Lock' and query like '%levee_staff_%' and pid <> pg_backend_pid())""", connection);
            if ((bool)(await waiting.ExecuteScalarAsync(Ct))!)
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        // Done without waiting: what the caller asserts next tells which.
        await Task.Delay(200, Ct);
    }
}
