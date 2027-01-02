using System.Net;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's account's ending racing every way a membership of theirs is made, as the runtime role, in both orders: the way in
/// first, held open while the ending waits, then the ending takes what it made too; or the ending first, holding the subject,
/// while the way in waits, then is refused. And two endings that hold what the other wants, which neither waits on for ever.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static readonly TimeSpan ClosingPatience = TimeSpan.FromSeconds(30);

    private static string ClosingGateName() => Guid.CreateVersion7().ToString("N");

    /// <summary>Until a backend of the database sleeps in a poll: an ending waiting on what another holds.</summary>
    private static Task ClosePollingAsync(Database db) => CloseActivityAsync(db, "An ending",
        "select count(*) from pg_stat_activity where datname = current_database() and wait_event = 'PgSleep'");

    /// <summary>Until a transaction of the database queues for an advisory lock: a way in waiting on the subject an ending holds.</summary>
    private static Task CloseWaitingAsync(Database db) => CloseActivityAsync(db, "A way in",
        "select count(*) from pg_locks l join pg_database d on d.oid = l.database where d.datname = current_database() and l.locktype = 'advisory' and not l.granted");

    private static async Task CloseActivityAsync(Database db, string what, string count)
    {
        var deadline = DateTime.UtcNow + ClosingPatience;
        while ((long)(await OwnerScalarAsync(db, count))! == 0)
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"{what} never waited.");
            }
            await Task.Delay(25, Ct);
        }
    }

    /// <summary>One way a membership of <paramref name="subject"/>'s is made: "ok" where it was, or what refused it (its code, or a Tool's SQLSTATE).</summary>
    private static async Task<string> MakeAsync(string path, WebApplication app, Database db, string subject, string? gate)
    {
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var platform = new SystemPrincipal("platform-admin");
        static string Outcome(Result<Unit> made) => made.IsSuccess ? "ok" : made.Error.Code;
        switch (path)
        {
            case "grant":
                return Outcome(await dispatcher.SendAsync(new GrantIn("ws", subject, "owner", gate), new Person("ws-owner"), Ct));
            case "org_grant":
                return Outcome(await dispatcher.SendAsync(new GrantAtOrg("race-org", subject, "owner", gate), new Person("org-owner"), Ct));
            case "platform_grant":
                return Outcome(await dispatcher.SendAsync(new PlatformOrg("race-org", subject, "inviter", Found: false, gate), platform, Ct));
            case "accept":
                return Outcome(await dispatcher.SendAsync(new ClosingAccept("invited-ws", gate), new Person(subject), Ct));
            case "accept_org":
                return Outcome(await dispatcher.SendAsync(new ClosingAcceptOrg("race-org", gate), new Person(subject), Ct));
            case "found":
                return Outcome(await dispatcher.SendAsync(new FoundAccount($"new-{subject}", gate), new Person(subject), Ct));
            case "found_second":
                return Outcome(await dispatcher.SendAsync(new FoundAccount($"new-{subject}", gate, SecondOwner: "second"), new Person(subject), Ct));
            case "found_org":
                return Outcome(await dispatcher.SendAsync(new PlatformOrg("new-org", subject, "owner", Found: true, gate), platform, Ct));
            case "found_org_second":
                return Outcome(await dispatcher.SendAsync(new PlatformOrg("new-org", subject, "owner", Found: true, gate, SecondOwner: "second"), platform, Ct));
            case "owner" or "owner_org":
                await using (var connection = new NpgsqlConnection(db.Owner))
                {
                    await connection.OpenAsync(Ct);
                    await using var transaction = await connection.BeginTransactionAsync(Ct);
                    try
                    {
                        _ = path == "owner"
                            ? await LeveeOwner.GrantMembershipAsync(transaction, "boot", subject, ["inviter"], Ct)
                            : await LeveeOwner.GrantParentMembershipAsync(transaction, "race-org", subject, ["inviter"], Ct);
                    }
                    catch (PostgresException e)
                    {
                        return e.SqlState;
                    }
                    await ClosingGate.PassAsync(gate, Ct);
                    await transaction.CommitAsync(Ct);
                    return "ok";
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(path));
        }
    }

    /// <summary>Where each way in leads: a partition's or an organization's, and its key.</summary>
    private static (string Table, string Column, string Place) Made(string path, string subject) => path switch
    {
        "grant" => ("levee_membership", "partition", "ws"),
        "accept" => ("levee_membership", "partition", "invited-ws"),
        "found" or "found_second" => ("levee_membership", "partition", $"new-{subject}"),
        "owner" => ("levee_membership", "partition", "boot"),
        "found_org" or "found_org_second" => ("levee_parent_membership", "parent", "new-org"),
        _ => ("levee_parent_membership", "parent", "race-org"),
    };

    [Theory]
    [InlineData("grant", true)]
    [InlineData("grant", false)]
    [InlineData("org_grant", true)]
    [InlineData("org_grant", false)]
    [InlineData("platform_grant", true)]
    [InlineData("platform_grant", false)]
    [InlineData("accept", true)]
    [InlineData("accept", false)]
    [InlineData("accept_org", true)]
    [InlineData("accept_org", false)]
    [InlineData("found", true)]
    [InlineData("found_second", true)]
    [InlineData("found", false)]
    [InlineData("found_org", true)]
    [InlineData("found_org_second", true)]
    [InlineData("found_org", false)]
    [InlineData("owner", true)]
    [InlineData("owner", false)]
    [InlineData("owner_org", true)]
    [InlineData("owner_org", false)]
    public async Task A_membership_made_as_the_account_ends_is_ended_with_it_or_refused(string path, bool madeFirst)
    {
        var db = await ClosingDatabaseAsync();
        await OrganizationsAsync(db);
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (ro, token) = await CloserAsync(app, db, http, $"ro.{path}.{madeFirst}@example.test", tenant: false);
        await ConfirmedAsync(app, ro, $"ro.{path}.{madeFirst}@example.test");
        await MemberAsync(db, "ws", "ws-owner", "owner");
        await OrgMemberOfAsync(db, "race-org", "org-owner", "owner");
        await MemberAsync(db, "invited-ws", "ws-owner", "owner");
        await MemberAsync(db, "invited-ws", "ws-inviter", "inviter");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        if (path == "accept")
        {
            var invited = await dispatcher.SendAsync(new InviteByAddress("invited-ws", $"ro.{path}.{madeFirst}@example.test", "inviter"), new Person("ws-inviter"), Ct);
            Assert.True(invited.IsSuccess, invited.Error?.Message);
        }
        if (path == "accept_org")
        {
            var invited = await dispatcher.SendAsync(new OrgInvite("race-org", $"ro.{path}.{madeFirst}@example.test", "owner"), new Person("org-owner"), Ct);
            Assert.True(invited.IsSuccess, invited.Error?.Message);
        }
        var (table, column, place) = Made(path, ro);
        var gate = ClosingGateName();
        string made;
        (HttpStatusCode Status, JsonElement Body) closed;

        if (madeFirst)
        {
            var making = Task.Run(() => MakeAsync(path, app, db, ro, gate), Ct);
            if (await Task.WhenAny(making, ClosingGate.For(gate).Reached.Task).WaitAsync(ClosingPatience, Ct) == making)
            {
                Assert.Fail($"The way in ended before its gate: {await making}");
            }
            var closing = Task.Run(() => SendAsync(http, "accounts.end_mine", new { }, token), Ct);
            await ClosePollingAsync(db);
            ClosingGate.For(gate).Released.TrySetResult();
            made = await making.WaitAsync(ClosingPatience, Ct);
            closed = await closing.WaitAsync(ClosingPatience, Ct);
        }
        else
        {
            var closing = Task.Run(() => SendAsync(http, "accounts.end_mine", new { gate }, token), Ct);
            await ClosingGate.For(gate).Reached.Task.WaitAsync(ClosingPatience, Ct);
            var making = Task.Run(() => MakeAsync(path, app, db, ro, gate: null), Ct);
            if (await Task.WhenAny(making, CloseWaitingAsync(db)).WaitAsync(ClosingPatience, Ct) == making)
            {
                Assert.Fail($"The way in ended without waiting: {await making}");
            }
            ClosingGate.For(gate).Released.TrySetResult();
            closed = await closing.WaitAsync(ClosingPatience, Ct);
            made = await making.WaitAsync(ClosingPatience, Ct);
        }

        var held = (long)(await OwnerScalarAsync(db, $"select count(*) from {table} where {column} = '{place}' and subject = '{ro}'"))!;
        if (!madeFirst)
        {
            // Waited on the ending, then refused by what it left: the subject never comes back.
            Assert.True(closed.Status == HttpStatusCode.OK, closed.Body.ToString());
            Assert.Equal(path.StartsWith("owner", StringComparison.Ordinal) ? LeveeSchema.AccountEndedState : LeveeErrors.AccountEnded, made);
            Assert.Equal(0L, held);
            if (path == "accept")
            {
                Assert.Equal("pending", await OwnerScalarAsync(db, "select state from levee_invitation where partition = 'invited-ws'"));
            }
            return;
        }
        Assert.Equal("ok", made);
        if (path is "found" or "found_org")
        {
            // What it made is theirs alone to own, so the ending would leave it with none: everything of the ending rolls back.
            Assert.Equal((HttpStatusCode.Conflict, LeveeErrors.LastOwner), (closed.Status, CodeOf(closed)));
            Assert.Equal(1L, held);
            Assert.Equal(0L, await OwnerScalarAsync(db, $"select count(*) from levee_subject_ended where subject = '{ro}'"));
            return;
        }
        // Committed as the ending waited for the subject, and found by its look again: ended with the rest.
        Assert.True(closed.Status == HttpStatusCode.OK, closed.Body.ToString());
        Assert.Equal(0L, held);
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_subject_ended where subject = '{ro}'"));
    }

    [Fact]
    public async Task An_account_ended_while_its_own_tenants_ending_holds_the_tenant_waits_for_it_and_neither_hangs()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (sy, token) = await CloserAsync(app, db, http, "sy.close@example.test");
        var gate = ClosingGateName();

        // The tenant's own write holds it exclusively, and the person's row in it, before its handler ends anything.
        var tenant = Task.Run(() => SendAsync(http, "accounts.close_all", new { account = sy, gateBefore = gate }, token), Ct);
        await ClosingGate.For(gate).Reached.Task.WaitAsync(ClosingPatience, Ct);
        var alone = Task.Run(() => SendAsync(http, "accounts.end_mine", new { }, token), Ct);
        await ClosePollingAsync(db);
        ClosingGate.For(gate).Released.TrySetResult();
        var tenantClosed = await tenant.WaitAsync(ClosingPatience, Ct);
        var aloneClosed = await alone.WaitAsync(ClosingPatience, Ct);

        Assert.True(tenantClosed.Status == HttpStatusCode.OK, tenantClosed.Body.ToString());
        // After the tenant's commit there's nothing left of theirs to end: it finds the account ended, or is told to try again.
        Assert.True(aloneClosed.Status == HttpStatusCode.OK || CodeOf(aloneClosed) == LeveeErrors.Contention, aloneClosed.Body.ToString());
        Assert.Equal("memberships= orgs= ended=1 account_ended=1 tenant_ended=1 kept=1 rows=0 places=0", await ClosedStateAsync(db, sy, sy));
    }

    [Fact]
    public async Task Two_endings_from_opposite_organizations_each_holding_what_the_other_wants_end_without_waiting_for_ever()
    {
        var db = await ClosingDatabaseAsync();
        await OrganizationsAsync(db);
        await using var app = await HostAsync(db);
        using var first = Client(app);
        using var second = Client(app);
        var (tia, tias) = await CloserAsync(app, db, first, "tia.close@example.test", tenant: false);
        var (uma, umas) = await CloserAsync(app, db, second, "uma.close@example.test", tenant: false);
        foreach (var organization in new[] { "org-one", "org-two" })
        {
            await OrgMemberOfAsync(db, organization, "zed", "owner");
            await OrgMemberOfAsync(db, organization, tia, "inviter");
            await OrgMemberOfAsync(db, organization, uma, "inviter");
        }
        var (one, two) = (ClosingGateName(), ClosingGateName());

        // Each write at its organization's level holds that organization's turn from its pin, then ends an account that's the other's member too.
        var tiaCloses = Task.Run(() => SendAsync(first, "accounts.end_mine_at_org", new { organization = "org-one", gate = one }, tias), Ct);
        var umaCloses = Task.Run(() => SendAsync(second, "accounts.end_mine_at_org", new { organization = "org-two", gate = two }, umas), Ct);
        await ClosingGate.For(one).Reached.Task.WaitAsync(ClosingPatience, Ct);
        await ClosingGate.For(two).Reached.Task.WaitAsync(ClosingPatience, Ct);
        ClosingGate.For(one).Released.TrySetResult();
        await ClosePollingAsync(db);
        ClosingGate.For(two).Released.TrySetResult();
        var answers = new[] { await tiaCloses.WaitAsync(ClosingPatience, Ct), await umaCloses.WaitAsync(ClosingPatience, Ct) };

        Assert.All(answers, a => Assert.True(a.Status == HttpStatusCode.OK || CodeOf(a) == LeveeErrors.Contention, a.Body.ToString()));
        Assert.Contains(answers, a => a.Status == HttpStatusCode.OK);
        Assert.Equal("org-one:zed,org-two:zed", await OwnerScalarAsync(db, $"""
            select string_agg(parent || ':' || subject, ',' order by parent, subject) from levee_parent_membership
              where parent in ('org-one', 'org-two') and subject not in ({string.Join(", ", answers.Zip([tia, uma])
                .Where(a => a.First.Status != HttpStatusCode.OK).Select(a => $"'{a.Second}'").DefaultIfEmpty("''"))})
            """));
    }
}
