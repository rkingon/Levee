using System.Net;
using Levee.ApiAccess;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// Credentials the platform names: a key or a client issued, listed and revoked at the target its operation names, held to its
/// caller's words; and a receipt for one, made into the credential only by the staff person who asked, as the Credentials page
/// sends for them.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static Task<Result<T>> PlatformAsync<T>(WebApplication app, IOperation<T> operation, Principal caller) =>
        app.Services.GetRequiredService<Dispatcher>().SendAsync(operation, caller, Ct);

    private static Backoffice Crm(params string[] access) => new("crm", new HashSet<string>(["platform-credentials", .. access], StringComparer.Ordinal));

    [Fact]
    public async Task The_platform_issues_lists_and_revokes_a_key_at_the_target_it_names_held_to_its_words()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var crm = Crm("integration", "signed-in");

        var own = await PlatformAsync(app, new NamedKeyIssue(Guid.CreateVersion7(), "acme:live", null, ["integration", "signed-in"]), crm);
        var held = await PlatformAsync(app, new NamedKeyIssue(Guid.CreateVersion7(), "acme:live", "agent:1", ["signed-in"]), crm);
        var otherMode = await PlatformAsync(app, new NamedKeyIssue(Guid.CreateVersion7(), "acme:test", null, ["signed-in"]), crm);
        var beyond = await PlatformAsync(app, new NamedKeyIssue(Guid.CreateVersion7(), "acme:live", null, ["anywhere"]), crm);
        var reserved = await PlatformAsync(app, new NamedKeyIssue(Guid.CreateVersion7(), "acme:live", null, ["levee.directory.read"]), crm);

        var who = await SendAsync(http, "identity.whoami", new { }, own.Value.Key);
        var heldWho = await SendAsync(http, "identity.whoami", new { }, held.Value.Key);
        var scopeKeys = await PlatformAsync(app, new NamedKeyList("acme:live", null), crm);
        var holderKeys = await PlatformAsync(app, new NamedKeyList("acme:live", "agent:1"), crm);
        var wrongTarget = await PlatformAsync(app, new NamedKeyRevoke(held.Value.Id, "acme:live", null), crm);
        var revoked = await PlatformAsync(app, new NamedKeyRevoke(held.Value.Id, "acme:live", "agent:1"), crm);

        Assert.Equal($"Integration:{own.Value.Prefix}:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal("agent:1", heldWho.Body.GetProperty("holder").GetString());
        Assert.True(otherMode.IsSuccess, otherMode.Error?.Message);
        Assert.Equal(LeveeErrors.AccessBeyondIssuer, beyond.Error?.Code);
        Assert.Equal(LeveeErrors.AccessReserved, reserved.Error?.Code);
        Assert.Equal([own.Value.Id], scopeKeys.Value);
        Assert.Equal([held.Value.Id], holderKeys.Value);
        Assert.False(wrongTarget.Value);
        Assert.True(revoked.Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, "identity.whoami", new { }, held.Value.Key)).Status);
        Assert.Equal("crm", await OwnerScalarAsync(db, $"select issued_by from levee_api_key where id = '{own.Value.Id}'"));
    }

    [Fact]
    public async Task The_platform_registers_a_client_at_a_scope_key_or_a_parent_and_never_at_a_holder()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var crm = Crm("integration");

        var atScope = await PlatformAsync(app, new NamedClientIssue(Guid.CreateVersion7(), "acme:live", null, ["integration"]), crm);
        var atParent = await PlatformAsync(app, new NamedClientIssue(Guid.CreateVersion7(), null, "globex", ["integration"]), crm);
        var byReceiptAtHolder = await PlatformAsync(app, new ReceiptIssue(Guid.CreateVersion7(), Key: false, "acme:live", "agent:1", null, ["integration"]), new StaffMember("sam", "s1"));
        var keyAtParent = await PlatformAsync(app, new ReceiptIssue(Guid.CreateVersion7(), Key: true, null, null, "globex", ["integration"]), new StaffMember("sam", "s1"));
        var scoped = await PlatformAsync(app, new NamedClientList("acme:live", null), crm);
        var parented = await PlatformAsync(app, new NamedClientList(null, "globex"), crm);

        Assert.Equal([atScope.Value], scoped.Value);
        Assert.Equal([atParent.Value], parented.Value);
        Assert.Equal(LeveeErrors.InvalidInput, byReceiptAtHolder.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, keyAtParent.Error?.Code);
        Assert.Equal("globex", await OwnerScalarAsync(db, $"select parent from levee_registered_client where client_id = '{atParent.Value}'"));
    }

    /// <summary>
    /// A receipt is no credential until the staff person who asked redeems it on the Credentials page: once, before it lapses;
    /// the same person as any other staff principal sees, takes and declines none of it; a repeat of the request answers the
    /// same receipt, and the request reused for anything else is refused.
    /// </summary>
    [Fact]
    public async Task A_receipt_becomes_its_credential_only_when_its_staff_person_redeems_it_once()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var sam = new StaffMember("sam", "s1");
        var samOnPage = new StaffSignedIn("sam");
        var request = Guid.CreateVersion7();

        var receipt = await PlatformAsync(app, new ReceiptIssue(request, Key: true, "acme:live", null, null, ["signed-in", "integration"]), sam);
        var again = await PlatformAsync(app, new ReceiptIssue(request, Key: true, "acme:live", null, null, ["integration", "signed-in"]), sam);
        var changed = await PlatformAsync(app, new ReceiptIssue(request, Key: true, "acme:live", null, null, ["signed-in"]), sam);
        var nothingYet = await OwnerScalarAsync(db, "select count(*) from levee_api_key");
        var pending = await PlatformAsync(app, new ReceiptPending(), samOnPage);
        var offPage = await PlatformAsync(app, new ReceiptPending(), sam);
        var othersPending = await PlatformAsync(app, new ReceiptPending(), new StaffSignedIn("kim"));
        var byOther = await PlatformAsync(app, new ReceiptRedeem(receipt.Value), new StaffSignedIn("kim"));
        var byCredential = await PlatformAsync(app, new ReceiptRedeem(receipt.Value), new Backoffice("sam", new HashSet<string>(["platform-credentials"], StringComparer.Ordinal)));
        var byStaffOffPage = await PlatformAsync(app, new ReceiptRedeem(receipt.Value), sam);
        var declinedOffPage = await PlatformAsync(app, new ReceiptCancel(receipt.Value), sam);
        var redeemed = await PlatformAsync(app, new ReceiptRedeem(receipt.Value), samOnPage);
        var twice = await PlatformAsync(app, new ReceiptRedeem(receipt.Value), samOnPage);
        var who = await SendAsync(http, "identity.whoami", new { }, redeemed.Value.Secret);

        Assert.True(receipt.IsSuccess, receipt.Error?.Message);
        Assert.Equal(receipt.Value, again.Value);
        Assert.Equal(LeveeErrors.IdempotencyMismatch, changed.Error?.Code);
        Assert.Equal(0L, nothingYet);
        Assert.Equal([receipt.Value], pending.Value);
        Assert.Empty(offPage.Value);
        Assert.Empty(othersPending.Value);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, byOther.Error?.Code);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, byCredential.Error?.Code);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, byStaffOffPage.Error?.Code);
        Assert.False(declinedOffPage.Value);
        Assert.True(redeemed.Value.Key);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, twice.Error?.Code);
        Assert.Equal($"Integration:{redeemed.Value.PublicId}:acme:live", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}:{who.Body.GetProperty("scope")}");
        Assert.Equal("sam", await OwnerScalarAsync(db, $"select issued_by from levee_api_key where id = '{redeemed.Value.Id}'"));
        Assert.Equal("redeemed:true", await OwnerScalarAsync(db, $"select ended || ':' || (credential = '{redeemed.Value.Id}') from levee_credential_receipt where id = '{receipt.Value}'"));
        Assert.Empty((await PlatformAsync(app, new ReceiptPending(), samOnPage)).Value);
    }

    [Fact]
    public async Task A_receipt_lapsed_cancelled_or_raced_is_redeemed_once_at_most_and_a_client_is_let_in_as_its_made()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var sam = new StaffMember("sam", "s1");
        var samOnPage = new StaffSignedIn("sam");
        Task<Result<Guid>> ReceiptAsync(bool key = true) =>
            PlatformAsync(app, new ReceiptIssue(Guid.CreateVersion7(), key, key ? "acme:live" : null, null, key ? null : "globex", ["integration"]), sam);

        var lapsing = await ReceiptAsync();
        await OwnerScalarAsync(db, $"update levee_credential_receipt set redeem_by = now() - interval '1 second' where id = '{lapsing.Value}'");
        var lapsed = await PlatformAsync(app, new ReceiptRedeem(lapsing.Value), samOnPage);
        var cancelling = await ReceiptAsync();
        var cancelled = await PlatformAsync(app, new ReceiptCancel(cancelling.Value), samOnPage);
        var afterCancel = await PlatformAsync(app, new ReceiptRedeem(cancelling.Value), samOnPage);
        var raced = await ReceiptAsync();
        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PlatformAsync(app, new ReceiptRedeem(raced.Value), samOnPage)));
        var client = await ReceiptAsync(key: false);
        var madeClient = await PlatformAsync(app, new ReceiptRedeem(client.Value), samOnPage);

        Assert.Equal(LeveeErrors.ReceiptUnavailable, lapsed.Error?.Code);
        Assert.True(cancelled.Value);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, afterCancel.Error?.Code);
        Assert.Single(both, r => r.IsSuccess);
        Assert.All(both.Where(r => !r.IsSuccess), r => Assert.Equal(LeveeErrors.ReceiptUnavailable, r.Error?.Code));
        Assert.Equal(1L, await OwnerScalarAsync(db, "select count(*) from levee_api_key"));
        Assert.False(madeClient.Value.Key);
        Assert.Equal(true, await OwnerScalarAsync(db,
            $"select handed_over_at is not null and parent = 'globex' and hash = sha256(convert_to('{madeClient.Value.Secret}', 'UTF8')) from levee_registered_client where id = '{madeClient.Value.Id}'"));
    }

    /// <summary>Levee's own administration's words are no credential's, issued in a scope's write or adopted by the owner alike.</summary>
    [Fact]
    public async Task Levees_own_words_are_issued_to_no_key_or_client_however_its_made()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var ada = new Person(await OwnerOfAsync(db, "acme"));

        var inScope = await IssueAsync(app, ada, "acme:live", "integration", "levee.jobs.write");
        await using var connection = new Npgsql.NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var adopted = await Assert.ThrowsAsync<ArgumentException>(() => Levee.EntityFrameworkCore.LeveeOwner.AdoptClientAsync(transaction, "acme:live", Guid.CreateVersion7(),
            "crm-app", System.Security.Cryptography.SHA256.HashData("s"u8), ["integration", "levee.directory.write"], "public", Ct));

        Assert.Equal(LeveeErrors.AccessReserved, inScope.Error?.Code);
        Assert.StartsWith(Levee.EntityFrameworkCore.PostgresChecks.ClientAdoptedReserved.Format("crm-app", "levee.directory.write"), adopted.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Levee's own credential operations: asked for by staff, a receipt and never a secret; taken only as the Credentials page
    /// sends for its person, the redemption never reachable by name over HTTP nor by app code sending it as any other staff
    /// principal; a revocation approved call by call; a back office refused, staff's alone.
    /// </summary>
    [Fact]
    public async Task Levees_credential_operations_answer_a_receipt_the_staff_person_redeems_on_the_credentials_page_alone()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var sam = new StaffMember("sam", "s1");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        var asked = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration", "signed-in"]), sam, Ct);
        var byBackOffice = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), Crm("integration"), Ct);
        var pending = await dispatcher.SendAsync(new Levee.Admin.PendingCredentials(), new StaffSignedIn("sam"), Ct);
        var overHttp = await SendAsync(http, "levee.credentials.redeem", new { receipt = asked.Value.Receipt }, null);
        var offPage = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(asked.Value.Receipt), sam, Ct);
        var taken = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(asked.Value.Receipt), new StaffSignedIn("sam"), Ct);
        var who = await SendAsync(http, "identity.whoami", new { }, taken.Value.Secret);
        var listed = await dispatcher.SendAsync(new Levee.Admin.ListKeys("acme:live"), sam, Ct);
        var revoke = await dispatcher.SendAsync(new Levee.Admin.RevokeKey(taken.Value.Id, "acme:live"), sam, Ct);

        Assert.True(asked.IsSuccess, asked.Error?.Message);
        Assert.Equal(LeveeErrors.StaffOnly, byBackOffice.Error?.Code);
        Assert.Equal([("api_key", "scope acme:live", "integration,signed-in")], pending.Value.Select(p => (p.Kind, p.Target, string.Join(',', p.Access))));
        Assert.Equal(LeveeErrors.UnknownOperation, Code(overHttp.Body));
        Assert.Equal(LeveeErrors.ReceiptUnavailable, offPage.Error?.Code);
        Assert.Equal("api_key", taken.Value.Kind);
        Assert.Equal($"Integration:{taken.Value.PublicId}", $"{who.Body.GetProperty("kind")}:{who.Body.GetProperty("subject")}");
        Assert.Equal([taken.Value.Id], listed.Value.Select(k => k.Id));
        Assert.Equal(LeveeErrors.ApprovalRequired, revoke.Error?.Code);
    }

    /// <summary>
    /// A destructive operation of Levee's opened beyond staff, sent by a caller who isn't staff: refused as Levee.Identity's approval
    /// keeps none for it, naming no receipt, since no one could approve it.
    /// </summary>
    [Fact]
    public async Task A_destructive_call_opened_beyond_staff_names_no_receipt_where_no_one_approves_its_caller()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, staff: true, levee: o => o.BeyondStaff<Levee.Admin.RevokeKey>());

        var revoked = await PlatformAsync(app, new Levee.Admin.RevokeKey(Guid.CreateVersion7(), "acme:live"), Crm("levee.credentials.write"));

        Assert.Equal(LeveeErrors.ApprovalRequired, revoked.Error?.Code);
        Assert.Contains("no one approves a call of this caller's", revoked.Error!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("receipt", revoked.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>
    /// A destructive call is kept for approval only for staff the Approvals page serves: where the app recognizes its staff itself
    /// and keeps no platform staff (no o.Staff()), or keeps it and no live grant holds the caller, it's refused naming no receipt,
    /// and nothing is kept that no one could approve.
    /// </summary>
    [Fact]
    public async Task A_destructive_call_is_kept_for_approval_only_for_staff_the_approvals_page_serves()
    {
        var db = await DatabaseAsync();
        Result<Unit> appsOwn, ungranted;
        await using (var app = await HostAsync(db))
        {
            appsOwn = await PlatformAsync(app, new OpsForget(Guid.NewGuid().ToString("N")), new StaffMember("ada", "s1"));
        }
        await using (var app = await HostAsync(db, staff: true))
        {
            ungranted = await PlatformAsync(app, new OpsForget(Guid.NewGuid().ToString("N")), new StaffMember("bea", "s2"));
        }

        Assert.All(new[] { appsOwn, ungranted }, refused =>
        {
            Assert.Equal(LeveeErrors.ApprovalRequired, refused.Error?.Code);
            Assert.Contains("no one approves a call of this caller's", refused.Error!.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("receipt", refused.Error.Message, StringComparison.Ordinal);
        });
        Assert.Equal(0L, await OwnerScalarAsync(db, "select count(*) from levee_staff_approval"));
    }

    /// <summary>What a staff connection's consent answers as it's asked: set by the test, as the identity provider would read it.</summary>
    private sealed class ConsentStanding : IStaffStanding
    {
        public bool Holds { get; set; } = true;

        public List<(string Subject, StaffConsent Connection)> Asked { get; } = [];

        /// <summary>What the clock says of it once the call's own statements have run: set by the test.</summary>
        public bool StillHolds { get; set; } = true;

        public Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct)
        {
            Asked.Add((subject, connection));
            return Task.FromResult(Holds);
        }

        public bool Still(string subject, StaffConsent connection) => Holds && StillHolds;
    }

    /// <summary>
    /// A credential an AI's client asks for through a staff connection is redeemed by the person only while the consent it was asked
    /// under, and the staff grant behind it, still hold; a connection its token didn't bind asks for nothing.
    /// </summary>
    [Fact]
    public async Task A_receipt_asked_through_a_staff_connection_is_redeemed_only_while_its_consent_holds()
    {
        var db = await DatabaseAsync();
        var standing = new ConsentStanding();
        await using var app = await HostAsync(db, services: s => s.AddScoped<IStaffStanding>(_ => standing));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var words = new HashSet<string>(["levee.credentials.read", "levee.credentials.write", "integration"], StringComparer.Ordinal);
        var consent = new StaffConsent("consent-1", Guid.CreateVersion7(), "https://localhost/mcp", "claude-ai");
        var connection = new StaffConnection("sam", "claude-ai", words);
        StaffDelegation.Keep(connection, consent);
        var sam = new StaffSignedIn("sam");

        var unbound = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), new StaffConnection("sam", "claude-ai", words), Ct);
        var first = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), connection, Ct);
        var second = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), connection, Ct);
        var pending = await dispatcher.SendAsync(new Levee.Admin.PendingCredentials(), sam, Ct);
        var byConnection = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(first.Value.Receipt), connection, Ct);
        standing.Holds = false;
        var withdrawn = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(first.Value.Receipt), sam, Ct);
        standing.Holds = true;
        var held = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(second.Value.Receipt), sam, Ct);

        Assert.False(unbound.IsSuccess);
        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.All(pending.Value, p => Assert.Equal("claude-ai", p.Client));
        Assert.False(byConnection.IsSuccess);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, withdrawn.Error?.Code);
        Assert.True(held.IsSuccess, held.Error?.Message);
        Assert.All(standing.Asked, a => Assert.Equal(("sam", consent), a));
        // Each issue and each redemption through the connection held it.
        Assert.Equal(4, standing.Asked.Count);
    }

    /// <summary>
    /// A receipt asked for through a staff connection whose standing ends while it's issued, or a credential while it's minted
    /// (the connection's deadline passing as either waits), leaves nothing: no receipt, no credential, the receipt still open.
    /// </summary>
    [Fact]
    public async Task A_receipt_issued_or_redeemed_as_its_staff_connections_deadline_passes_leaves_nothing()
    {
        var db = await DatabaseAsync();
        var standing = new ConsentStanding();
        await using var app = await HostAsync(db, services: s => s.AddScoped<IStaffStanding>(_ => standing));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var words = new HashSet<string>(["levee.credentials.read", "levee.credentials.write", "integration"], StringComparer.Ordinal);
        var consent = new StaffConsent("consent-1", Guid.CreateVersion7(), "https://localhost/mcp", "claude-ai");
        var connection = new StaffConnection("sam", "claude-ai", words);
        StaffDelegation.Keep(connection, consent);
        var sam = new StaffSignedIn("sam");

        standing.StillHolds = false;
        var lapsedIssue = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), connection, Ct);
        var receiptsAfterIssue = await OwnerScalarAsync(db, "select count(*) from levee_credential_receipt");
        standing.StillHolds = true;
        var issued = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), connection, Ct);
        var keys = await OwnerScalarAsync(db, "select count(*) from levee_api_key");
        standing.StillHolds = false;
        var lapsedRedemption = await dispatcher.SendAsync(new Levee.Admin.RedeemCredential(issued.Value.Receipt), sam, Ct);

        Assert.Equal(LeveeErrors.Unauthenticated, lapsedIssue.Error?.Code);
        Assert.Equal(0L, receiptsAfterIssue);
        Assert.True(issued.IsSuccess, issued.Error?.Message);
        Assert.Equal(LeveeErrors.ReceiptUnavailable, lapsedRedemption.Error?.Code);
        Assert.Equal(keys, await OwnerScalarAsync(db, "select count(*) from levee_api_key"));
        Assert.Equal(1L, await OwnerScalarAsync(db, $"select count(*) from levee_credential_receipt where id = '{issued.Value.Receipt}' and ended is null"));
    }

    /// <summary>
    /// A redemption waiting on its credential's lead (a rotation in flight) while its receipt lapses mints nothing: the receipt's
    /// lifetimes are read once the lead is held.
    /// </summary>
    [Fact]
    public async Task A_receipt_that_lapses_while_its_redemption_waits_on_its_lead_mints_nothing()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var sam = new StaffSignedIn("sam");
        var issued = await dispatcher.SendAsync(new Levee.Admin.IssueKey(Guid.CreateVersion7(), "acme:live", ["integration"]), new StaffMember("sam", "s1"), Ct);
        Assert.True(issued.IsSuccess, issued.Error?.Message);
        // A second left to redeem it in.
        await OwnerScalarAsync(db, $"update levee_credential_receipt set redeem_by = clock_timestamp() + interval '1 second' where id = '{issued.Value.Receipt}'");
        var keys = await OwnerScalarAsync(db, "select count(*) from levee_api_key");

        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var rotating = await owner.BeginTransactionAsync(Ct);
        await using (var rotate = new NpgsqlCommand("select 1 from levee_credential_lead for update", owner, rotating))
        {
            await rotate.ExecuteNonQueryAsync(Ct);
        }
        var redeeming = dispatcher.SendAsync(new Levee.Admin.RedeemCredential(issued.Value.Receipt), sam, Ct);
        await LockWaitedAsync(db.Owner, "levee_credential_receipt_redeem", redeeming);
        // Lapsed as it waits on the lead.
        while (await OwnerScalarAsync(db, $"select clock_timestamp() > redeem_by from levee_credential_receipt where id = '{issued.Value.Receipt}'") is not true)
        {
            await Task.Delay(50, Ct);
        }
        await rotating.RollbackAsync(Ct);
        var redeemed = await redeeming;

        Assert.Equal(LeveeErrors.ReceiptUnavailable, redeemed.Error?.Code);
        Assert.Equal(keys, await OwnerScalarAsync(db, "select count(*) from levee_api_key"));
    }
}
