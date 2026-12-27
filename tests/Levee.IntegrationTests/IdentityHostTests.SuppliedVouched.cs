using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// An email a scheme the app supplies vouches for, judged by one read of the app's for every such scheme: the login's own
/// scheme, the provider's last answer and the tenant's trust as it is at each read. Never a confirmed address; an answer
/// outside the tenant's domains vouches for nothing, and the app's refusal of it is a page.
/// </summary>
public sealed partial class IdentityHostTests
{
    /// <summary>The test's reading of a provider's answer: the verified flag and the email, from the same identity.</summary>
    private static string? SaidVerified(string scheme, ClaimsPrincipal login) =>
        login.Identities.FirstOrDefault(i => i.FindFirst("email_verified")?.Value == "true")?.FindFirst(ClaimTypes.Email)?.Value;

    private static string DomainOf(string address) => address[(address.LastIndexOf('@') + 1)..];

    private static void SuppliedVouching(SignInMethods m) =>
        Supplied(m.EmailVouchedBy(SaidVerified, (scheme, address) => new TrustSuppliedDomain(scheme, DomainOf(address))));

    private static TrustSuppliedDomain ThrowingTrust(string scheme, string address) => throw new InvalidOperationException("The trust couldn't be made.");

    private static string Domain() => $"d{Guid.NewGuid():N}.test";

    private static string Mailbox(string domain) => $"p{Guid.NewGuid():N}@{domain}";

    /// <summary>The person's addresses as a handler of theirs reads them, typed.</summary>
    private static async Task<IReadOnlyList<HeldAddress>> MineAsync(WebApplication app, string subject)
    {
        var mine = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new MyAddresses(), new Person(subject), Ct);
        Assert.True(mine.IsSuccess, mine.Error?.Message);
        return mine.Value;
    }

    /// <summary>A sign-in with a supplied login an account holds, back through its callback.</summary>
    private static async Task SuppliedSignInAsync(WebApplication app, FakeProvider provider, string name, string subject, string email, bool verified)
    {
        using var http = Client(app);
        using var challenged = await ChallengeAsync(http, name);
        using var callback = await http.GetAsync(provider.Approve(challenged, subject, email, verified), Ct);
        using var signedIn = await http.GetAsync(callback.Headers.Location!.ToString().TrimStart('/'), Ct);
        Assert.Equal("/", signedIn.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_supplied_schemes_tenant_vouches_for_its_own_domains_alone_and_trust_withdrawn_holds_at_the_next_read()
    {
        var db = await DatabaseAsync();
        var (corp, other, corpName, otherName, keys) = (Provider(), Provider(), SchemeName(), SchemeName(), Keys());
        var (corpDomain, otherDomain) = (Domain(), Domain());
        Supply(corpName, corp);
        Supply(otherName, other);
        SuppliedTrust.Domains[corpName] = [corpDomain];
        SuppliedTrust.Domains[otherName] = [otherDomain];
        await using var app = await HostAsync(db, SuppliedVouching, services: Reaching(keys, corp, other));
        var (kim, lee) = (Mailbox(corpDomain), Mailbox(corpDomain));

        var kims = await SignedUpAsync(app, corp, corpName, Guid.NewGuid().ToString("N"), kim);
        // Another tenant's provider naming an address at corp's domain: its own tenant vouches for its own domain alone.
        var lees = await SignedUpAsync(app, other, otherName, Guid.NewGuid().ToString("N"), lee);
        var vouched = await MineAsync(app, kims);
        var joined = await InvitedAndAcceptedAsync(app, db, kim, kims);
        var user = await FindAsync(app, kims);
        IdentityUser? holder;
        using (var scope = app.Services.CreateScope())
        {
            holder = await scope.ServiceProvider.GetRequiredService<Levee.Identity.Accounts>().HolderAsync(CodeChannel.Email, kim, Ct);
        }
        SuppliedTrust.Domains[corpName] = [];
        var withdrawn = await MineAsync(app, kims);
        var refused = await InvitedAndAcceptedAsync(app, db, kim, kims);

        var only = Assert.Single(vouched);
        Assert.Equal((kim.ToUpperInvariant(), AddressVerification.Vouched), (only.Address.ToUpperInvariant(), only.Verification));
        Assert.Equal("inviter", joined.Value);
        Assert.Equal((null, false), (user!.Email, user.EmailConfirmed));
        Assert.Null(holder);
        Assert.Empty(withdrawn);
        Assert.Equal(LeveeErrors.Uninvited, refused.Error?.Code);
        Assert.Empty(await MineAsync(app, lees));
        Assert.Contains(SuppliedTrust.Asked, a => a == (corpName, corpDomain, $"sso:{corpName}", SignInCaller.Subject));
    }

    [Fact]
    public async Task A_supplied_login_vouches_only_while_its_scheme_resolves_to_the_provider_it_was_made_with()
    {
        var db = await DatabaseAsync();
        var (provider, other, name, keys, domain) = (Provider(), Provider(), SchemeName(), Keys(), Domain());
        Supply(name, provider);
        SuppliedTrust.Domains[name] = [domain];
        await using var app = await HostAsync(db, SuppliedVouching, services: Reaching(keys, provider, other));
        var account = await SignedUpAsync(app, provider, name, Guid.NewGuid().ToString("N"), Mailbox(domain));

        // Two reads in one scope: the second judged by the source as it answers then, not as the first found it.
        string[] before, withdrawn, rebound;
        using (var scope = app.Services.CreateScope())
        {
            before = await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(account), "test", Ct);
            SuppliedSchemes.Answers[name] = null;
            withdrawn = await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(account), "test", Ct);
            Supply(name, other);
            rebound = await VerifiedAddresses.OfAsync(scope.ServiceProvider, new Person(account), "test", Ct);
        }
        Supply(name, provider);

        Assert.Single(before);
        Assert.Empty(withdrawn);
        Assert.Empty(rebound);
        Assert.Single(await MineAsync(app, account));
    }

    [Fact]
    public async Task No_tenant_a_failed_read_or_the_providers_word_withdrawn_vouches_for_nothing()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, domain, subject) = (Provider(), SchemeName(), Keys(), Domain(), Guid.NewGuid().ToString("N"));
        var time = new ShiftedTime();
        Supply(name, provider);
        SuppliedTrust.Domains[name] = [domain];
        await using var app = await HostAsync(db, SuppliedVouching, services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddSingleton<TimeProvider>(time);
        });
        var email = Mailbox(domain);
        var account = await SignedUpAsync(app, provider, name, subject, email);

        SuppliedTrust.Domains.TryRemove(name, out _);
        var noTenant = await MineAsync(app, account);
        SuppliedTrust.Domains[name] = [domain];
        SuppliedTrust.Failing[name] = "fail";
        var failed = await MineAsync(app, account);
        SuppliedTrust.Failing[name] = "throw";
        var threw = await MineAsync(app, account);
        SuppliedTrust.Failing.TryRemove(name, out _);
        time.Shift += TimeSpan.FromSeconds(2);
        await SuppliedSignInAsync(app, provider, name, subject, email, verified: false);
        var unverified = await MineAsync(app, account);
        time.Shift += TimeSpan.FromSeconds(2);
        await SuppliedSignInAsync(app, provider, name, subject, email, verified: true);

        Assert.Empty(noTenant);
        Assert.Empty(failed);
        Assert.Empty(threw);
        Assert.Empty(unverified);
        Assert.Single(await MineAsync(app, account));
    }

    [Fact]
    public async Task An_answer_outside_its_tenants_domains_reaches_no_client_and_claims_no_invitation_or_staff_grant()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, domain, outside) = (Provider(), SchemeName(), Keys(), Domain(), Domain());
        Supply(name, provider);
        SuppliedTrust.Domains[name] = [domain];
        await using var app = await HostAsync(db, m => SuppliedVouching(m.Decides(a => new DecideByTenant(a.Subject, a.Login?.Provider,
            a.Login?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Email)?.Value is { } e ? DomainOf(e) : null, a.Staff, a.Invitations.Count))),
            services: Reaching(keys, provider), staff: true);
        var (bob, kim) = (Mailbox(outside), Mailbox(domain));
        var grant = await StaffGrantAsync(app, "staff.grant_domain", new { domain = outside });
        var inviter = $"inviter-{Guid.NewGuid():N}";
        var partition = await PartitionAsync(db, inviter);
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new InviteByAddress(partition, bob, "inviter"), new Person(inviter), Ct)).IsSuccess);

        async Task<(string Account, JsonElement Authorized)> SignsUpAndAuthorizesAsync(string email)
        {
            using var http = Client(app);
            var subject = Guid.NewGuid().ToString("N");
            using var challenged = await ChallengeAsync(http, name);
            using var asked = await CalledBackAsync(http, provider.Approve(challenged, subject, email));
            using var made = await PostAsync(http, "Identity/Account/ExternalLogin", "New", ("Nonce", Nonce(await asked.Content.ReadAsStringAsync(Ct))));
            return ((await HolderOfAsync(app, name, subject))!, await AuthorizedAsync(http, "web"));
        }

        var (bobs, refused) = await SignsUpAndAuthorizesAsync(bob);
        var (_, admitted) = await SignsUpAndAuthorizesAsync(kim);
        var listed = (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new ListStaff(), PlatformAdmin, Ct)).Value;

        Assert.Equal("access_denied", Error(refused));
        Assert.True(admitted.TryGetProperty("access_token", out _), admitted.ToString());
        Assert.Empty(await MineAsync(app, bobs));
        Assert.Equal((false, 0), (SuppliedTrust.Decided[bobs].Staff, SuppliedTrust.Decided[bobs].Invitations));
        Assert.Empty(listed.Single(g => g.Id == grant.Id).Subjects);
        Assert.Equal(LeveeErrors.Uninvited, (await app.Services.GetRequiredService<Dispatcher>().SendAsync(new JoinInvited(partition), new Person(bobs), Ct)).Error?.Code);
    }

    [Fact]
    public async Task The_apps_own_refusal_of_a_supplied_providers_answer_is_a_page_and_signs_no_one_in()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, domain, subject) = (Provider(), SchemeName(), Keys(), Domain(), Guid.NewGuid().ToString("N"));
        Supply(name, provider);
        await using var app = await HostAsync(db, Supplied, services: s =>
        {
            Reaching(keys, provider)(s);
            s.ConfigureAll<OpenIdConnectOptions>(o => o.Events.OnTokenValidated = context =>
            {
                if (context.Principal?.FindFirstValue(ClaimTypes.Email) is not { } email || DomainOf(email) != domain)
                {
                    context.Fail("The answer is outside the tenant's domains.");
                }
                return Task.CompletedTask;
            });
        });
        var linked = Guid.NewGuid().ToString("N");
        var account = await SignedUpAsync(app, provider, name, linked, Mailbox(domain));

        // Each browser comes back with an answer outside the tenant's domains: one no account holds, one an account's login.
        async Task<(HttpResponseMessage Page, HttpResponseMessage Logins)> RefusedAsync(string key)
        {
            using var http = Client(app);
            using var challenged = await ChallengeAsync(http, name);
            var page = await CalledBackAsync(http, provider.Approve(challenged, key, Mailbox(Domain())));
            return (page, await http.GetAsync("Identity/Account/Logins", Ct));
        }

        var (newcomer, newcomers) = await RefusedAsync(subject);
        var (returning, returnings) = await RefusedAsync(linked);

        foreach (var (page, logins) in new[] { (newcomer, newcomers), (returning, returnings) })
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("didn't finish", await TextAsync(page), StringComparison.Ordinal);
            Assert.Contains("/Identity/Account/ExternalLogin", page.RequestMessage!.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            Assert.Equal("/Identity/Account/Login", logins.Headers.Location?.AbsolutePath);
            page.Dispose();
            logins.Dispose();
        }
        Assert.Null(await HolderOfAsync(app, name, subject));
        Assert.Equal(account, await HolderOfAsync(app, name, linked));
    }

    [Fact]
    public async Task A_trust_that_throws_as_its_read_is_made_vouches_for_nothing_and_keeps_the_persons_other_addresses()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, domain) = (Provider(), SchemeName(), Keys(), Domain());
        Supply(name, provider);
        SuppliedTrust.Domains[name] = [domain];
        await using var app = await HostAsync(db, m => Supplied(m.EmailVouchedBy(SaidVerified, ThrowingTrust)),
            services: Reaching(keys, provider));
        var account = await SignedUpAsync(app, provider, name, Guid.NewGuid().ToString("N"), Mailbox(domain));
        var confirmed = Address();
        await ConfirmAsync(app, account, email: confirmed);

        var only = Assert.Single(await MineAsync(app, account));

        Assert.Equal((confirmed, AddressVerification.Confirmed), (only.Address, only.Verification));
    }

    [Fact]
    public async Task A_parents_write_reading_its_callers_addresses_where_a_supplied_scheme_would_vouch_is_refused_with_the_fix()
    {
        var db = await DatabaseAsync();
        var (provider, name, keys, domain) = (Provider(), SchemeName(), Keys(), Domain());
        Supply(name, provider);
        SuppliedTrust.Domains[name] = [domain];
        var logs = new Logs();
        await using var app = await HostAsync(db, SuppliedVouching, services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        var account = await SignedUpAsync(app, provider, name, Guid.NewGuid().ToString("N"), Mailbox(domain));
        var organization = $"org-{Guid.NewGuid():N}";
        await using (var owner = new NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var transaction = await owner.BeginTransactionAsync(Ct);
            await LeveeOwner.GrantParentMembershipAsync(transaction, organization, account, ["owner"], Ct);
            await transaction.CommitAsync(Ct);
        }

        var refusal = await RefusedAsync(logs, () => app.Services.GetRequiredService<Dispatcher>().SendAsync(new OrgWriteReadingAddresses(organization), new Person(account), Ct));

        Assert.Contains("identity.org_addresses, a write at a parent's level", refusal, StringComparison.Ordinal);
        Assert.Single(await MineAsync(app, account));
    }

    [Fact]
    public async Task Trusting_supplied_schemes_with_none_supplied_or_by_a_read_sign_in_cant_send_refuses_the_Hosts_start()
    {
        var db = await DatabaseAsync();
        (Action<SignInMethods> Methods, string Says)[] wrong =
        [
            (m => Codes(m.ExternalLogins().EmailVouchedBy(SaidVerified, (s, a) => new TrustSuppliedDomain(s, a))), "trusts the schemes the app supplies, and it supplies none"),
            (m => Supplied(m.EmailVouchedBy(SaidVerified, (s, a) => new TrustSuppliedDomainWritten(s, a))), "TrustSuppliedDomainWritten, named by o.SignIn.EmailVouchedBy, isn't declared"),
            (m => Supplied(m.EmailVouchedBy(SaidVerified, (s, a) => new TrustSuppliedDomainKept(s, a))), "TrustSuppliedDomainKept, named by o.SignIn.EmailVouchedBy, isn't declared"),
            (m => Supplied(m.EmailVouchedBy(SaidVerified, (s, a) => new TrustSuppliedDomainAtParent(s, a))), "TrustSuppliedDomainAtParent, named by o.SignIn.EmailVouchedBy, isn't declared"),
        ];

        for (var i = 0; i < wrong.Length; i++)
        {
            var refused = await Record.ExceptionAsync(() => HostAsync(db, wrong[i].Methods, services: TestProviderAdded));
            Assert.True(refused is InvalidOperationException { Message: var message } && message.Contains(wrong[i].Says, StringComparison.Ordinal)
                && message.Contains("Fix:", StringComparison.Ordinal), $"{i}: {refused}");
        }
        Assert.Throws<ArgumentException>(() => SignInMethodsOf(m => SuppliedVouching(m.EmailVouchedBy(SaidVerified, (s, a) => new TrustSuppliedDomain(s, a)))));
    }
}

/// <summary>Each tenant's verified domains by its provider's scheme, as the app's table keeps them, and what its read was asked.</summary>
public static class SuppliedTrust
{
    public static readonly ConcurrentDictionary<string, string[]> Domains = new();

    /// <summary>A scheme whose read answers an error ("fail") or throws ("throw").</summary>
    public static readonly ConcurrentDictionary<string, string> Failing = new();

    public static readonly ConcurrentQueue<(string Scheme, string Domain, string? Scope, string? Caller)> Asked = new();

    /// <summary>What happens as a scheme's read answers, before its answer is back.</summary>
    public static readonly ConcurrentDictionary<string, Action> Answering = new();

    public static readonly ConcurrentDictionary<string, DecideByTenant> Decided = new();

    public static bool Trusts(string? scheme, string? domain) =>
        scheme is not null && domain is not null && Domains.TryGetValue(scheme, out var domains) && domains.Contains(domain, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Whether a supplied scheme's tenant has verified a domain: read in that tenant's scope, as a module's table is.</summary>
[Operation("identity.supplied_trust", "sign-in", Internal = true, Errors = ["probe.unavailable"])]
public sealed record TrustSuppliedDomain(string Scheme, string Domain) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "sso:" + Scheme;
}

internal sealed class TrustSuppliedDomainHandler : IOperationHandler<TrustSuppliedDomain, bool>
{
    public Task<Result<bool>> HandleAsync(TrustSuppliedDomain operation, OperationContext context, CancellationToken ct)
    {
        SuppliedTrust.Asked.Enqueue((operation.Scheme, operation.Domain, context.Scope.Key, (context.Principal as SystemPrincipal)?.Subject));
        if (SuppliedTrust.Answering.TryRemove(operation.Scheme, out var answering))
        {
            answering();
        }
        return SuppliedTrust.Failing.GetValueOrDefault(operation.Scheme) switch
        {
            "fail" => Task.FromResult<Result<bool>>(Error.Unavailable("probe.unavailable", "The tenants' table couldn't be read.")),
            "throw" => throw new InvalidOperationException("The tenants' table threw."),
            _ => Task.FromResult<Result<bool>>(SuppliedTrust.Trusts(operation.Scheme, operation.Domain)),
        };
    }
}

/// <summary>A trust that writes: refused as the Host starts.</summary>
[Operation("identity.supplied_trust_written", "sign-in", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record TrustSuppliedDomainWritten(string Scheme, string Domain) : IOperation<bool>;

internal sealed class TrustSuppliedDomainWrittenHandler : IOperationHandler<TrustSuppliedDomainWritten, bool>
{
    public Task<Result<bool>> HandleAsync(TrustSuppliedDomainWritten operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<bool>>(false);
}

/// <summary>A trust kept: refused as the Host starts, since a kept answer would outlive the trust withdrawn.</summary>
[Operation("identity.supplied_trust_kept", "sign-in", Internal = true, Unscoped = true)]
[Cached(Seconds = 60)]
public sealed record TrustSuppliedDomainKept(string Scheme, string Domain) : IOperation<bool>;

internal sealed class TrustSuppliedDomainKeptHandler : IOperationHandler<TrustSuppliedDomainKept, bool>
{
    public Task<Result<bool>> HandleAsync(TrustSuppliedDomainKept operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<bool>>(false);
}

/// <summary>A trust read at a parent's level, which the system that sends it holds none of: refused as the Host starts.</summary>
[Operation("identity.supplied_trust_parent", "sign-in", Internal = true, Level = ScopeLevel.Parent)]
public sealed record TrustSuppliedDomainAtParent(string Scheme, string Domain) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Scheme;
}

internal sealed class TrustSuppliedDomainAtParentHandler : IOperationHandler<TrustSuppliedDomainAtParent, bool>
{
    public Task<Result<bool>> HandleAsync(TrustSuppliedDomainAtParent operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<bool>>(false);
}

/// <summary>Who signs into which client: a supplied login only where its tenant trusts the domain its provider answered.</summary>
[Operation("identity.decide_by_tenant", "sign-in", Internal = true, Unscoped = true)]
public sealed record DecideByTenant(string Subject, string? Scheme, [property: Personal] string? Domain, bool Staff, int Invitations) : IOperation<SignInAs>;

internal sealed class DecideByTenantHandler : IOperationHandler<DecideByTenant, SignInAs>
{
    public Task<Result<SignInAs>> HandleAsync(DecideByTenant operation, OperationContext context, CancellationToken ct)
    {
        SuppliedTrust.Decided[operation.Subject] = operation;
        return Task.FromResult<Result<SignInAs>>(operation.Scheme is null || SuppliedTrust.Trusts(operation.Scheme, operation.Domain) ? SignInAs.Person : SignInAs.Refused);
    }
}

/// <summary>A write at an organization's level that reads its caller's verified addresses.</summary>
[Operation("identity.org_addresses", "anywhere", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record OrgWriteReadingAddresses(string Organization) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class OrgWriteReadingAddressesHandler(ICallerAddresses addresses) : IOperationHandler<OrgWriteReadingAddresses, int>
{
    public async Task<Result<int>> HandleAsync(OrgWriteReadingAddresses operation, OperationContext context, CancellationToken ct) =>
        (await addresses.MineAsync(ct)).Count;
}
