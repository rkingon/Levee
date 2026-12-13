using System.Collections.Concurrent;
using System.Net;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A first sign-in by a login the app provisions: the app's write sent once Identity holds the login, in the partition its
/// scheme is provisioned in, done once for each account and login for good, whichever path sends it and however often.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void Provisioning(SignInMethods m) => Codes(m
        .ExternalLogins(name => new ReadSuppliedScheme(name), (SuppliedProvider p) => Bound(Scheme(p)), () => new ListedSuppliedSchemes())
        .EmailVouchedBy(SaidByItsIssuer, (scheme, address) => new TrustSuppliedDomain(scheme, DomainOf(address)))
        .Provisions(first =>
        {
            ProvisionedSchemes.Sent[first.Subject] = first;
            return new ProvisionMember(first.Partition, first.Subject, first.ProviderKey);
        }));

    /// <summary>
    /// The verified email only as the scheme's own issuer said it: what the provider's principal carries, and no copy of its
    /// claims kept without their issuer, so a provisioning judged by an address read from anything else is refused.
    /// </summary>
    private static string? SaidByItsIssuer(string scheme, System.Security.Claims.ClaimsPrincipal login) =>
        SuppliedSchemes.Answers.GetValueOrDefault(scheme) is { } supplied && SaidVerified(scheme, login) is { } email
            && login.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Issuer.TrimEnd('/') == supplied.Issuer.TrimEnd('/')
            ? email
            : null;

    private static ExternalScheme Bound(ExternalScheme scheme) =>
        ProvisionedSchemes.Bindings.TryGetValue(scheme.Name, out var bound) ? scheme.ProvisionedIn(bound.Partition, bound.Direct) : scheme;

    /// <summary>
    /// A tenant's provider, its logins provisioned in the tenant: the scheme's name and the tenant's partition, the tenant
    /// vouching for a domain of its own.
    /// </summary>
    private static (FakeProvider Provider, string Name, string Partition) Provisioned(bool direct = true)
    {
        var (provider, name, partition) = (Provider(), SchemeName(), "tenant" + Guid.NewGuid().ToString("N")[..12]);
        Supply(name, provider);
        ProvisionedSchemes.Bindings[name] = (partition, direct);
        var domain = ProvisionedSchemes.Domains[name] = Domain();
        SuppliedTrust.Domains[name] = [domain];
        return (provider, name, partition);
    }

    /// <summary>The verified address a provider says for one of its people, at the domain its tenant vouches for.</summary>
    private static string At(string name, string subject) => $"{subject}@{ProvisionedSchemes.Domains[name]}";

    private static async Task<Result<Unit>> AsAppAsync(WebApplication app, IOperation<Unit> operation)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Dispatcher>().SendAsync(operation, new SystemPrincipal("levee.identity"), Ct);
    }

    private static async Task<IReadOnlyList<TenantMember>> MembersAsync(WebApplication app, string partition)
    {
        using var scope = app.Services.CreateScope();
        var listed = await scope.ServiceProvider.GetRequiredService<Dispatcher>().SendAsync(new ListTenantMembers(partition), new SystemPrincipal("levee.identity"), Ct);
        Assert.True(listed.IsSuccess, listed.Error?.Message);
        return listed.Value;
    }

    /// <summary>A partition with its owner, as the app's own write makes it, so a member may be granted and revoked.</summary>
    private static async Task FoundedAsync(WebApplication app, string partition) =>
        Assert.True((await AsAppAsync(app, new FoundTenant(partition, "owner-" + partition))).IsSuccess);

    private static int Effects(string partition, string subject) => ProvisionedSchemes.Effects.GetValueOrDefault($"{partition}->{subject}");

    /// <summary>The identity role's own connection: what the sign-in store's tables are reached as.</summary>
    private static NpgsqlConnection AsIdentity(Database db) =>
        new(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString);

    private static async Task<int> LockWaitsAsync(NpgsqlConnection connection, string kind)
    {
        // This test's database alone: another's waits say nothing of the overlap this one stages.
        await using var command = new NpgsqlCommand("""
            select count(*)::int from pg_locks l join pg_stat_activity a on a.pid = l.pid
            where not l.granted and a.datname = current_database() and (@kind = '' or l.locktype = @kind)
            """, connection);
        command.Parameters.AddWithValue("kind", kind);
        return (int)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            if (await condition())
            {
                return;
            }
            await Task.Delay(50, Ct);
        }
        Assert.Fail(what);
    }

    /// <summary>The account's login's provisioning as Identity's store records it: whether it's done, and whether the provider's answer is still kept.</summary>
    private static async Task<(bool Done, bool Evidence)?> RecordAsync(Database db, string subject, string name)
    {
        await using var identity = AsIdentity(db);
        await identity.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "select done_at is not null, evidence is not null from identity.levee_provisionings where subject = @subject and provider = @name", identity);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("name", name);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await reader.ReadAsync(Ct) ? (reader.GetBoolean(0), reader.GetBoolean(1)) : null;
    }

    /// <summary>Signs in with the scheme on a browser of its own, straight from the callback: where it sent the browser, and the page.</summary>
    private static async Task<(string? Location, string Page)> SignInWithAsync(WebApplication app, FakeProvider provider, string name, string subject, string? email = null)
    {
        using var http = Client(app);
        return await SignInWithAsync(http, provider, name, subject, email);
    }

    private static async Task<(string? Location, string Page)> SignInWithAsync(HttpClient http, FakeProvider provider, string name, string subject, string? email = null)
    {
        using var challenged = await ChallengeAsync(http, name);
        using var back = await BackAsync(http, provider.Approve(challenged, subject, email ?? At(name, subject)));
        return (back.Headers.Location?.ToString(), await TextAsync(back));
    }

    /// <summary>Back from the provider through the scheme's handler to the ExternalLogin page's callback, and what it answered.</summary>
    private static async Task<HttpResponseMessage> BackAsync(HttpClient http, string back)
    {
        using var handled = await http.GetAsync(back, Ct);
        Assert.Equal(HttpStatusCode.Redirect, handled.StatusCode);
        return await http.GetAsync(handled.Headers.Location!.ToString().TrimStart('/'), Ct);
    }

    [Fact]
    public async Task A_first_sign_in_makes_the_account_and_its_membership_in_the_schemes_partition_without_asking()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        var first = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        var record = await RecordAsync(db, account, name);
        var again = await SignInWithAsync(app, provider, name, subject);
        var sent = ProvisionedSchemes.Sent[account];

        Assert.Equal("/", first.Location);
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), record);
        Assert.Equal("/", again.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((partition, account, subject, name), (sent.Partition, sent.Subject, sent.ProviderKey, sent.Login.Provider));
        Assert.Contains(sent.Login.Claims, c => c.Value == "Kim");
    }

    [Fact]
    public async Task A_scheme_that_asks_still_asks_and_new_here_provisions_the_account_it_makes()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned(direct: false);
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        var account = await SignedUpAsync(app, provider, name, subject, At(name, subject));

        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
        Assert.Equal(1, Effects(partition, account));
    }

    [Fact]
    public async Task Two_first_callbacks_at_once_make_one_account_and_one_effect()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var a = Client(app);
        using var b = Client(app);
        using var challengedA = await ChallengeAsync(a, name);
        using var challengedB = await ChallengeAsync(b, name);
        var (backA, backB) = (provider.Approve(challengedA, subject, At(name, subject)), provider.Approve(challengedB, subject, At(name, subject)));
        await using var identity = AsIdentity(db);
        await identity.OpenAsync(Ct);
        var entered = ProvisionedSchemes.Entered[partition] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = ProvisionedSchemes.Held[partition] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Both callbacks past their lookup, neither attached: each waits on the scheme's name, which the test holds.
        await using (var take = new NpgsqlCommand("select pg_advisory_lock(hashtextextended('levee_external_scheme:' || @name, 0))", identity))
        {
            take.Parameters.AddWithValue("name", name);
            await take.ExecuteNonQueryAsync(Ct);
        }
        var calledA = BackAsync(a, backA);
        var calledB = BackAsync(b, backB);
        await UntilAsync(async () => await LockWaitsAsync(identity, "advisory") >= 2, "Both callbacks came to wait on the scheme's name.");
        await using (var release = new NpgsqlCommand("select pg_advisory_unlock(hashtextextended('levee_external_scheme:' || @name, 0))", identity))
        {
            release.Parameters.AddWithValue("name", name);
            await release.ExecuteNonQueryAsync(Ct);
        }
        // The first's write held open until the second's send waits on its claim.
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await UntilAsync(async () => await LockWaitsAsync(identity, "") >= 1, "The second send came to wait on the first's claim.");
        held.SetResult();
        using var doneA = await calledA;
        using var doneB = await calledB;
        var account = (await HolderOfAsync(app, name, subject))!;

        Assert.Equal(("/", "/"), (doneA.Headers.Location?.ToString(), doneB.Headers.Location?.ToString()));
        Assert.Equal(1, Effects(partition, account));
        Assert.Single(await MembersAsync(app, partition), m => m.Subject == account);
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_send_that_failed_is_sent_again_at_the_next_sign_in_and_makes_one_effect()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        ProvisionedSchemes.FailingOnce[partition] = true;

        var failed = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        var waiting = await RecordAsync(db, account, name);
        var again = await SignInWithAsync(app, provider, name, subject);

        Assert.Null(failed.Location);
        Assert.Contains("Your sign-in couldn't be finished just now, so you weren't signed in.", failed.Page, StringComparison.Ordinal);
        Assert.Equal((false, true), waiting);
        Assert.Equal("/", again.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
    }

    [Fact]
    public async Task A_send_that_failed_is_sent_again_by_the_sweep_and_makes_one_effect()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        ProvisionedSchemes.FailingOnce[partition] = true;

        await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        await SweepAsync(app);
        var unsettled = Effects(partition, account);
        await using (var identity = AsIdentity(db))
        {
            await identity.OpenAsync(Ct);
            await using var settle = new NpgsqlCommand("update identity.levee_provisionings set attached_at = attached_at - interval '6 minutes' where subject = @subject", identity);
            settle.Parameters.AddWithValue("subject", account);
            await settle.ExecuteNonQueryAsync(Ct);
        }
        await SweepAsync(app);
        await SweepAsync(app);

        Assert.Equal(0, unsettled);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
    }

    [Fact]
    public async Task A_write_committed_and_not_recorded_is_answered_done_even_by_another_operation_and_a_revoked_membership_stays_revoked()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        // The identity role can't record it: the app's write commits, Identity's acknowledgement is lost.
        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.levee_provisionings from identity;");
        var lost = await SignInWithAsync(app, provider, name, subject);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.levee_provisionings to identity;");
        var account = (await HolderOfAsync(app, name, subject))!;
        var committed = await MembersAsync(app, partition);
        var revoked = await AsAppAsync(app, new RevokeTenantMember(partition, account));
        // The app's provisioning changed since: another operation, the same login's one claim.
        await using var changed = await HostAsync(db, m => Codes(m
            .ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Bound(Scheme(p)), () => new ListedSuppliedSchemes())
            .EmailVouchedBy(SaidByItsIssuer, (scheme, address) => new TrustSuppliedDomain(scheme, DomainOf(address)))
            .Provisions(first => new ProvisionMemberAgain(first.Partition, first.Subject))), services: Reaching(keys, provider));
        var again = await SignInWithAsync(changed, provider, name, subject);
        var later = await SignInWithAsync(changed, provider, name, subject);

        Assert.Contains("Your sign-in couldn't be finished just now", lost.Page, StringComparison.Ordinal);
        Assert.Contains(new TenantMember(account, "inviter"), committed);
        Assert.True(revoked.IsSuccess, revoked.Error?.Message);
        Assert.Equal(("/", "/"), (again.Location, later.Location));
        Assert.Equal(1, Effects(partition, account));
        Assert.DoesNotContain(await MembersAsync(app, partition), m => m.Subject == account);
        Assert.Equal((true, false), await RecordAsync(db, account, name));
        Assert.True(await KeptForGoodAsync(db));
    }

    [Fact]
    public async Task A_write_committed_and_not_recorded_is_answered_done_though_the_operation_made_now_is_sent_in_another_partition()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.levee_provisionings from identity;");
        var lost = await SignInWithAsync(app, provider, name, subject);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.levee_provisionings to identity;");
        var account = (await HolderOfAsync(app, name, subject))!;
        // Its partition passes the check on the instance made, so the send reaches the dispatcher, which reads back another.
        await using var changed = await HostAsync(db, m => Codes(m
            .ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Bound(Scheme(p)), () => new ListedSuppliedSchemes())
            .EmailVouchedBy(SaidByItsIssuer, (scheme, address) => new TrustSuppliedDomain(scheme, DomainOf(address)))
            .Provisions(first => new ProvisionMemberCanonical(CanonicalTenant.Of(first.Partition), first.Subject))), services: Reaching(keys, provider));
        // The claim unreadable: whether it committed is unknown, so it waits.
        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke execute on function levee_idempotency_claim(text, text, text, bytea, boolean) from app;");
        var unread = await SignInWithAsync(changed, provider, name, subject);
        var waiting = await RecordAsync(db, account, name);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant execute on function levee_idempotency_claim(text, text, text, bytea, boolean) to app;");
        var again = await SignInWithAsync(changed, provider, name, subject);

        Assert.Contains("Your sign-in couldn't be finished just now", lost.Page, StringComparison.Ordinal);
        Assert.Contains("Your sign-in couldn't be finished just now", unread.Page, StringComparison.Ordinal);
        Assert.Equal((false, true), waiting);
        Assert.Equal("/", again.Location);
        Assert.Equal((1, 0), (Effects(partition, account), Effects(partition.ToUpperInvariant(), account)));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
    }

    /// <summary>Whether every once-claim is kept for good: no lifetime its sweep could pass.</summary>
    private static async Task<bool> KeptForGoodAsync(Database db)
    {
        await using var owner = new NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select count(*) > 0 and bool_and(expires_at = 'infinity') from levee_idempotency where operation = 'levee once'", owner);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_login_added_on_the_logins_page_is_provisioned_and_attached_again_is_never_provisioned_again_wherever_its_scheme_now_points()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject, address) = (Keys(), Guid.NewGuid().ToString("N"), Address());
        var elsewhere = "tenant" + Guid.NewGuid().ToString("N")[..12];
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        await FoundedAsync(app, elsewhere);
        using var http = Client(app);
        using var sent = await SendCodeAsync(http, address);
        using var signedIn = await VerifyAsync(http, address);

        async Task AddAsync()
        {
            using var add = await PostAsync(http, "Identity/Account/Logins", "Add", ("Provider", name));
            using var callback = await http.GetAsync(provider.Approve(add, subject, At(name, subject)), Ct);
            using var added = await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
        }
        await AddAsync();
        var account = (await HolderOfAsync(app, name, subject))!;
        var first = await MembersAsync(app, partition);
        using var removed = await PostAsync(http, "Identity/Account/Logins", "Remove", ("Provider", name), ("Key", subject));
        var gone = await HolderOfAsync(app, name, subject);
        ProvisionedSchemes.Bindings[name] = (elsewhere, true);
        // Taking a login off ends the cookie's sign-in, so the person proves it's them again to add it back.
        using var sentAgain = await SendCodeAsync(http, address);
        using var signedInAgain = await VerifyAsync(http, address);
        await AddAsync();

        Assert.Contains(new TenantMember(account, "inviter"), first);
        Assert.Null(gone);
        Assert.Equal(account, await HolderOfAsync(app, name, subject));
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal(0, Effects(elsewhere, account));
        Assert.DoesNotContain(await MembersAsync(app, elsewhere), m => m.Subject == account);
    }

    [Fact]
    public async Task A_login_removed_while_its_provisioning_is_sent_waits_for_it_and_the_grant_is_the_holders()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        var entered = ProvisionedSchemes.Entered[partition] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = ProvisionedSchemes.Held[partition] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = Client(app);
        using var challenged = await ChallengeAsync(http, name);
        var called = BackAsync(http, provider.Approve(challenged, subject, At(name, subject)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var account = (await HolderOfAsync(app, name, subject))!;

        await using var identity = AsIdentity(db);
        await identity.OpenAsync(Ct);
        await using var remove = new NpgsqlCommand("""delete from identity."AspNetUserLogins" where "LoginProvider" = @name and "ProviderKey" = @key""", identity);
        remove.Parameters.AddWithValue("name", name);
        remove.Parameters.AddWithValue("key", subject);
        var removing = remove.ExecuteNonQueryAsync(Ct);
        await using var watch = AsIdentity(db);
        await watch.OpenAsync(Ct);
        await UntilAsync(async () => await LockWaitsAsync(watch, "") >= 1, "The removal came to wait on the send.");
        var waited = !removing.IsCompleted;
        held.SetResult();
        using var done = await called;
        var removedRows = await removing;

        Assert.True(waited);
        Assert.Equal("/", done.Headers.Location?.ToString());
        Assert.Equal(1, removedRows);
        Assert.Equal(1, Effects(partition, account));
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_guest_signing_in_with_a_scheme_that_doesnt_ask_is_merged_into_the_logins_own_account_once_that_is_provisioned()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, m => Provisioning(m.Guests(p => new KeepGuestWork(p.Partition, p.Member))), services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var who = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;

        var signedIn = await SignInWithAsync(http, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;

        Assert.Equal("/", signedIn.Location);
        Assert.NotEqual(who, account);
        Assert.Equal(1, Outbox.Promotions.GetValueOrDefault($"{who}->{account}"));
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal(0, Effects(partition, who));
    }

    [Fact]
    public async Task A_guests_login_attached_and_its_promotion_never_begun_moves_to_its_own_account_with_its_first_provisioning_and_the_guest_is_merged_into_it()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, m => Provisioning(m.Guests(p => new KeepGuestWork(p.Partition, p.Member))), services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        using var http = Client(app);
        var guest = await GuestAsync(http);
        var who = (await SendAsync(http, "identity.whoami", new { }, Access(guest))).Body.GetProperty("subject").GetString()!;
        // The login attached to the guest, and the Host stopped before its promotion was decided.
        using (var scope = app.Services.CreateScope())
        {
            var schemes = scope.ServiceProvider.GetRequiredService<ExternalSchemes>();
            var offered = (await schemes.FindAsync(name, Ct))!;
            var user = (await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>().FindByIdAsync(who))!;
            Assert.True(await scope.ServiceProvider.GetRequiredService<Accounts>().AttachAsync(user, offered, new UserLoginInfo(name, subject, offered.DisplayName), null, Ct,
                SignInEvidence.Of(name, [new System.Security.Claims.Claim("name", "Kim, attached")]), At(name, subject)));
        }

        // Signed in elsewhere first: the login moves off the guest, which this browser still is.
        var elsewhere = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        var still = await SendAsync(http, "identity.whoami", new { }, Access(guest));
        var own = await SignInWithAsync(http, provider, name, subject);

        Assert.Equal("/", elsewhere.Location);
        Assert.NotEqual(who, account);
        Assert.Equal((HttpStatusCode.OK, who), (still.Status, still.Body.GetProperty("subject").GetString()));
        Assert.Equal("/", own.Location);
        Assert.Equal(1, Outbox.Promotions.GetValueOrDefault($"{who}->{account}"));
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal(0, Effects(partition, who));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
        // Provisioned from what the provider said when the login was attached to the guest, not at this sign-in.
        Assert.Contains(ProvisionedSchemes.Sent[account].Login.Claims, c => c.Value == "Kim, attached");
        Assert.Null(await RecordAsync(db, who, name));
    }

    [Fact]
    public async Task A_committed_write_whose_acknowledgement_was_lost_is_answered_done_though_its_admission_now_refuses_it()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        ProvisionedSchemes.RefusedOnceGranted[partition] = true;
        await using var app = await HostAsync(db, Provisioning, services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddScoped<IAdmission, RefusesProvisioningOnceGranted>();
        });
        await FoundedAsync(app, partition);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke update on identity.levee_provisionings from identity;");
        var lost = await SignInWithAsync(app, provider, name, subject);
        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant update on identity.levee_provisionings to identity;");
        var account = (await HolderOfAsync(app, name, subject))!;
        var again = await SignInWithAsync(app, provider, name, subject);

        Assert.Contains("Your sign-in couldn't be finished just now", lost.Page, StringComparison.Ordinal);
        Assert.Equal("/", again.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_first_sign_in_the_apps_write_refuses_grants_nothing_signs_no_one_in_and_is_admitted_once_the_tenant_vouches()
    {
        var db = await DatabaseAsync();
        var (provider, name, partition) = Provisioned();
        var (keys, subject) = (Keys(), Guid.NewGuid().ToString("N"));
        await using var app = await HostAsync(db, Provisioning, services: Reaching(keys, provider));
        await FoundedAsync(app, partition);
        // The provider answered an address outside the domains its tenant has verified.
        ProvisionedSchemes.Outside[partition] = true;

        var refused = await SignInWithAsync(app, provider, name, subject);
        var account = (await HolderOfAsync(app, name, subject))!;
        var members = await MembersAsync(app, partition);
        var waiting = await RecordAsync(db, account, name);
        ProvisionedSchemes.Outside.TryRemove(partition, out _);
        var admitted = await SignInWithAsync(app, provider, name, subject);

        Assert.Null(refused.Location);
        Assert.Contains("That sign-in isn't admitted here, so you weren't signed in.", refused.Page, StringComparison.Ordinal);
        Assert.DoesNotContain(members, m => m.Subject == account);
        Assert.Equal((false, true), waiting);
        Assert.Equal("/", admitted.Location);
        Assert.Equal(1, Effects(partition, account));
        Assert.Contains(new TenantMember(account, "inviter"), await MembersAsync(app, partition));
    }

    [Fact]
    public async Task Provisioning_is_held_to_a_supplied_scheme_bound_to_a_partition_and_a_write_of_its_partition()
    {
        var db = await DatabaseAsync();
        var (provider, name, _) = Provisioned();
        var keys = Keys();

        var unsupplied = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Codes(m.ExternalLogins()
            .Provisions(first => new ProvisionMember(first.Partition, first.Subject, first.ProviderKey))), services: TestProviderAdded));
        var read = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, m => Codes(m
            .ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Scheme(p))
            .Provisions(first => new ProvisionMemberRead(first.Partition, first.Subject)))));
        // Bound to a partition with nothing declared to provision it: a scheme answered so resolves to nothing.
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins(n => new ReadSuppliedScheme(n), (SuppliedProvider p) => Bound(Scheme(p)))),
            services: Reaching(keys, provider));
        using var http = Client(app);
        using var challenged = await ChallengeAsync(http, name);

        Assert.Contains("o.SignIn.Provisions and no external logins the app supplies", unsupplied.Message, StringComparison.Ordinal);
        Assert.Contains("ProvisionMemberRead, named by o.SignIn.Provisions, isn't declared as sign-in sends it", read.Message, StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new ExternalScheme(name, "x", new Uri("https://idp.test/"), "c").ProvisionedIn("tenant:sub"));
    }
}

/// <summary>How the tests' app binds its tenants' schemes, and what its provisioning did.</summary>
public static class ProvisionedSchemes
{
    public static readonly ConcurrentDictionary<string, (string Partition, bool Direct)> Bindings = new();

    /// <summary>The domain each scheme's people's addresses are at, whether or not its tenant vouches for it now.</summary>
    public static readonly ConcurrentDictionary<string, string> Domains = new();

    /// <summary>Committed grants, by partition and subject.</summary>
    public static readonly ConcurrentDictionary<string, int> Effects = new();

    /// <summary>The first sign-in each account's provisioning was last made from.</summary>
    public static readonly ConcurrentDictionary<string, FirstSignIn> Sent = new();

    public static readonly ConcurrentDictionary<string, bool> FailingOnce = new();

    /// <summary>Partitions whose provider answered an address outside their verified domains: their write refuses it.</summary>
    public static readonly ConcurrentDictionary<string, bool> Outside = new();

    /// <summary>Partitions whose admission refuses a member's provisioning once they've been granted.</summary>
    public static readonly ConcurrentDictionary<string, bool> RefusedOnceGranted = new();

    /// <summary>A partition's provisioning, told once its handler is in, and held there until it's let go.</summary>
    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Entered = new();

    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Held = new();

    public static async Task GrantAsync(IMemberships memberships, string partition, string subject, CancellationToken ct)
    {
        if (Entered.TryGetValue(partition, out var entered))
        {
            entered.TrySetResult();
        }
        if (Held.TryGetValue(partition, out var held))
        {
            await held.Task.WaitAsync(ct);
        }
        if (FailingOnce.TryRemove(partition, out _))
        {
            throw new InvalidOperationException("The tenant's membership couldn't be granted this once.");
        }
        await memberships.GrantAsync(subject, "inviter", ct);
        Effects.AddOrUpdate($"{partition}->{subject}", 1, (_, n) => n + 1);
    }
}

/// <summary>An admission reading what the provisioning made: a member already granted is refused it again.</summary>
[Refuses("tenant.member")]
internal sealed class RefusesProvisioningOnceGranted : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(operation is ProvisionMember p && ProvisionedSchemes.RefusedOnceGranted.ContainsKey(p.Partition)
            && ProvisionedSchemes.Effects.GetValueOrDefault($"{p.Partition}->{p.Subject}") > 0
                ? Error.Conflict("tenant.member", "Already the tenant's member.")
                : null);
}

/// <summary>A tenant's member, granted at their login's first sign-in by the tenant's provider.</summary>
[Operation("identity.provision_member", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["tenant.outside_domains"])]
public sealed record ProvisionMember(string Partition, string Subject, string ProviderKey) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class ProvisionMemberHandler(IMemberships memberships) : IOperationHandler<ProvisionMember, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProvisionMember operation, OperationContext context, CancellationToken ct)
    {
        if (ProvisionedSchemes.Outside.ContainsKey(operation.Partition))
        {
            return Error.Forbidden("tenant.outside_domains", "That address isn't at a domain the tenant has verified.");
        }
        await ProvisionedSchemes.GrantAsync(memberships, operation.Partition, operation.Subject, ct);
        return Unit.Value;
    }
}

/// <summary>The same provisioning, as the app declares it after a change.</summary>
[Operation("identity.provision_member_again", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProvisionMemberAgain(string Partition, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class ProvisionMemberAgainHandler(IMemberships memberships) : IOperationHandler<ProvisionMemberAgain, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProvisionMemberAgain operation, OperationContext context, CancellationToken ct)
    {
        await ProvisionedSchemes.GrantAsync(memberships, operation.Partition, operation.Subject, ct);
        return Unit.Value;
    }
}

/// <summary>A tenant's key, written as made and read back in upper case, as its converter canonicalizes it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(CanonicalTenantJson))]
[ValueObject(typeof(string))]
public readonly record struct CanonicalTenant
{
    private readonly string _key;

    private CanonicalTenant(string key) => _key = key;

    public static CanonicalTenant Of(string key) => new(key);

    public string Key() => _key;
}

internal sealed class CanonicalTenantJson : System.Text.Json.Serialization.JsonConverter<CanonicalTenant>
{
    public override CanonicalTenant Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        CanonicalTenant.Of(reader.GetString()!.ToUpperInvariant());

    public override void Write(System.Text.Json.Utf8JsonWriter writer, CanonicalTenant value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Key());
}

/// <summary>The same provisioning, its partition a key canonicalized as it's read: made in the row's case, sent in another.</summary>
[Operation("identity.provision_member_canonical", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProvisionMemberCanonical(CanonicalTenant Tenant, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant.Key();
}

internal sealed class ProvisionMemberCanonicalHandler(IMemberships memberships) : IOperationHandler<ProvisionMemberCanonical, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProvisionMemberCanonical operation, OperationContext context, CancellationToken ct)
    {
        await ProvisionedSchemes.GrantAsync(memberships, operation.Tenant.Key(), operation.Subject, ct);
        return Unit.Value;
    }
}

/// <summary>A provisioning declared a read: refused as the Host starts.</summary>
[Operation("identity.provision_member_read", "sign-in", Internal = true)]
public sealed record ProvisionMemberRead(string Partition, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class ProvisionMemberReadHandler : IOperationHandler<ProvisionMemberRead, Unit>
{
    public Task<Result<Unit>> HandleAsync(ProvisionMemberRead operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A tenant founded by the app, its owner granted.</summary>
[Operation("identity.tenant_found", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record FoundTenant(string Partition, string Owner) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class FoundTenantHandler(IMemberships memberships) : IOperationHandler<FoundTenant, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FoundTenant operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Owner, "owner", ct);
        return Unit.Value;
    }
}

/// <summary>A tenant's member revoked by the app.</summary>
[Operation("identity.tenant_revoke", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeTenantMember(string Partition, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class RevokeTenantMemberHandler(IMemberships memberships) : IOperationHandler<RevokeTenantMember, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RevokeTenantMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.RevokeAsync(operation.Subject, ct);
        return Unit.Value;
    }
}

public sealed record TenantMember(string Subject, string Role);

[Operation("identity.tenant_members", "sign-in", Internal = true)]
public sealed record ListTenantMembers(string Partition) : IOperation<IReadOnlyList<TenantMember>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class ListTenantMembersHandler(IMemberships memberships) : IOperationHandler<ListTenantMembers, IReadOnlyList<TenantMember>>
{
    public async Task<Result<IReadOnlyList<TenantMember>>> HandleAsync(ListTenantMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TenantMember>>.Success([.. (await memberships.ListAsync(ct)).Select(m => new TenantMember(m.Subject, m.Role))]);
}
