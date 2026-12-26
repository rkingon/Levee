using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

/// <summary>A text message to a phone number: a sign-in's code.</summary>
[Port]
public interface ITexter
{
    /// <param name="key">What the vendor answers once: a repeat with the same key sends nothing again.</param>
    Task<Result<Unit>> SendAsync(string phone, string text, [SendId] string key, CancellationToken ct);
}

internal sealed class SendSignInTextHandler(ITexter texter) : IOperationHandler<SendSignInText, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendSignInText operation, OperationContext context, CancellationToken ct) =>
        texter.SendAsync(operation.To, $"Your code is {operation.Code}. It works once, for ten minutes.", operation.SendId, ct);
}

// begin-snippet: sign-in-handlers
internal sealed class SendSignInEmailHandler(IMailer mailer) : IOperationHandler<SendSignInEmail, Unit>
{
    // Sent inline: a person is waiting at the page.
    public Task<Result<Unit>> HandleAsync(SendSignInEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail("platform", "Your sign-in code", $"Your code is {operation.Code}. It works once, for ten minutes.", operation.To),
            operation.SendId, ct);
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    // What the guest made stays in its partition, which becomes the member's: its owner, in the same write.
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Member, ["owner"], ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: sign-in-decision-handler
internal sealed class DecideSignInHandler(IOperatorAccounts operators) : IOperationHandler<DecideSignIn, SignInAs>
{
    // Admin is the platform's staff's alone (its grant, or the operators table), the portal its people's and guests', the
    // partners' console only someone who belongs to a tenant or is invited to one, and a connector acts for whoever connects it:
    // staff under the platform's grant as staff, anyone else as a member. What it reads is read at every token, so standing taken
    // away ends a session at its next refresh.
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct) =>
        (operation.Client, operation.Guest, operation.Granted || await operators.HoldsAsync(operation.Subject, ct)) switch
        {
            (_, false, _) when operation.ThirdParty => operation.Granted ? SignInAs.Staff : SignInAs.Person,
            ("admin", false, true) => SignInAs.Staff,
            ("portal", false, false) => SignInAs.Person,
            ("portal", true, _) => SignInAs.Guest,
            ("partners", false, false) when operation.Belongs => SignInAs.Person,
            _ => SignInAs.Refused,
        };
}
// end-snippet

// begin-snippet: staff-grant-handler
internal sealed class GrantStaffHandler(IStaff staff) : IOperationHandler<GrantStaff, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaff operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantAsync(operation.Address, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}

internal sealed class GrantStaffDomainHandler(IStaff staff) : IOperationHandler<GrantStaffDomain, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaffDomain operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantDomainAsync(operation.Domain, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}
// end-snippet

internal sealed class SignedOutHandler : IOperationHandler<SignedOut, Unit>
{
    // Nothing kept per sign-in here yet: an app that keeps what's open per sid ends it here.
    public Task<Result<Unit>> HandleAsync(SignedOut operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A tenant's own providers, each its row in the tenant's scope.</summary>
public interface ITenantSignOns : IRepository<TenantSignOn>
{
    Task<TenantSignOn?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// As <see cref="FindAsync"/>, in turn with every other configuring of <paramref name="id"/> in <paramref name="tenant"/>
    /// until this one's transaction ends: two first configurings never both find none.
    /// </summary>
    Task<TenantSignOn?> FindConfiguringAsync(string tenant, Guid id, CancellationToken ct);

    /// <summary>Writes a new provider now: false where another tenant's provider holds its id.</summary>
    Task<bool> TryAddAsync(TenantSignOn provider, CancellationToken ct);
}

/// <summary>A tenant's claims on domains, each its row in the tenant's scope.</summary>
public interface ISignOnDomains : IRepository<SignOnDomain>
{
    void Add(SignOnDomain domain);

    /// <summary>The tenant's own claim on <paramref name="name"/>, or null.</summary>
    Task<SignOnDomain?> FindAsync(string name, CancellationToken ct);

    /// <summary>
    /// As <see cref="FindAsync"/>, in turn with every other claim on <paramref name="name"/> in <paramref name="tenant"/> until
    /// this one's transaction ends: two first claims never both find none.
    /// </summary>
    Task<SignOnDomain?> FindClaimingAsync(string tenant, string name, CancellationToken ct);

    /// <summary>Writes a claim's verification now: false where another tenant's claim on that domain is verified.</summary>
    Task<bool> KeepVerifiedAsync(CancellationToken ct);
}

/// <summary>Whether a domain's DNS publishes a claim's proof: a TXT record at the domain.</summary>
[Port]
public interface IDomainProofs
{
    Task<bool> PublishedAsync(string domain, string proof, CancellationToken ct);
}

/// <summary>The domains the tenants verified, which route an address to a tenant's provider and which it vouches for.</summary>
[Port]
public interface ISignOnProviders
{
    /// <summary>The scheme of the provider whose tenant verified <paramref name="domain"/>, or null.</summary>
    Task<string?> RoutedAsync(string domain, CancellationToken ct);

    /// <summary>Whether the tenant whose provider <paramref name="scheme"/> is has verified <paramref name="domain"/>; false where there's none.</summary>
    Task<bool> VerifiedAsync(string scheme, string domain, CancellationToken ct);
}

// begin-snippet: supplied-scheme-handler
internal sealed class ReadSignOnProviderHandler(ITenantSignOns providers) : IOperationHandler<ReadSignOnProvider, SignOnProvider?>
{
    // Read in the tenant's scope the name says, by the row's id it says: a row another tenant keeps isn't there to find.
    public async Task<Result<SignOnProvider?>> HandleAsync(ReadSignOnProvider operation, OperationContext context, CancellationToken ct) =>
        Result<SignOnProvider?>.Success(SchemeName.ProviderOf(operation.Scheme) is { } id && await providers.FindAsync(id, ct) is { } provider
            ? new SignOnProvider(provider.Scheme, provider.Tenant, provider.Issuer, provider.ClientId, provider.Client is not null)
            : null);
}
// end-snippet

// begin-snippet: tenant-sign-on-configure-handler
internal sealed class ConfigureSignOnHandler(ITenantSignOns providers) : IOperationHandler<ConfigureSignOn, SignOnConfigured>
{
    // Its client id and secret change on its row, a secret entered again rotating it. Another issuer is another provider: a
    // row, and a name, of its own, so the logins the first made are never the second's.
    public async Task<Result<SignOnConfigured>> HandleAsync(ConfigureSignOn operation, OperationContext context, CancellationToken ct)
    {
        // Named first: a tenant key no scheme's name can carry is refused before anything's written.
        string scheme;
        try
        {
            scheme = SchemeName.Of(operation.Tenant, operation.Provider);
        }
        catch (ArgumentException)
        {
            return Error.Validation("sign_on.tenant_unnamed", "Single sign-on needs a tenant key of lower-case letters, digits, - and _, at most 64.");
        }
        // Checked before it's kept, as sign-in checks the scheme it's made into: the issuer is the row's for good, so one
        // sign-in can't reach would strand it.
        if (!Uri.TryCreate(operation.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps || issuer.UserInfo.Length > 0
            || issuer.Query.Length > 0 || issuer.Fragment.Length > 0)
        {
            return Error.Validation("sign_on.issuer_invalid", "The issuer is the provider's https address, exactly as its tokens name it.");
        }
        if (string.IsNullOrWhiteSpace(operation.ClientId) || operation.ClientSecret is { } entered && string.IsNullOrWhiteSpace(entered))
        {
            return Error.Validation("sign_on.client_invalid", "The client id, and a secret where one is entered, are what the provider issued the app: neither is blank.");
        }
        var found = await providers.FindConfiguringAsync(operation.Tenant, operation.Provider, ct);
        if (found is not null && found.Issuer != operation.Issuer)
        {
            return Error.Conflict("sign_on.issuer_changed", "That provider signs in at another issuer: configure the new one as a provider of its own.");
        }
        var provider = found ?? TenantSignOn.Add(operation.Provider, operation.Tenant, operation.Issuer, operation.ClientId);
        provider.UseClient(operation.ClientId);
        if (operation.ClientSecret is { } secret)
        {
            provider.EnterSecret(secret);
        }
        // Another tenant's provider is a row this tenant can't read, so its key answers, as the row is written.
        if (found is null && !await providers.TryAddAsync(provider, ct))
        {
            return Error.Conflict("sign_on.provider_taken", "Another tenant's provider has that id: configure yours under an id of its own.");
        }
        return new SignOnConfigured(scheme);
    }
}
// end-snippet

// begin-snippet: address-route-handler
internal sealed class RouteSignInAddressHandler(ISignOnProviders providers) : IOperationHandler<RouteSignInAddress, string?>
{
    // A phone number is no domain's: it signs in by its code.
    public async Task<Result<string?>> HandleAsync(RouteSignInAddress operation, OperationContext context, CancellationToken ct) =>
        Result<string?>.Success(operation.Address.Split('@') is [_, var domain] ? await providers.RoutedAsync(domain, ct) : null);
}
// end-snippet

// begin-snippet: supplied-vouch-handler
internal sealed class SignOnVouchesHandler(ISignOnProviders providers) : IOperationHandler<SignOnVouches, bool>
{
    public async Task<Result<bool>> HandleAsync(SignOnVouches operation, OperationContext context, CancellationToken ct) =>
        await providers.VerifiedAsync(operation.Scheme, operation.Domain, ct);
}
// end-snippet

// begin-snippet: provisioned-sign-in-handler
internal sealed class ProvisionSignOnMemberHandler(IMemberships memberships) : IOperationHandler<ProvisionSignOnMember, Unit>
{
    // Never sent again once it's granted, so a member the organization removes later stays removed.
    public async Task<Result<Unit>> HandleAsync(ProvisionSignOnMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, ["member"], ct);
        return Unit.Value;
    }
}
// end-snippet

internal static class SignOnDomains
{
    public static SignOnDomainClaim View(SignOnDomain domain) => new(domain.Name, domain.Proof, domain.Verified);
}

internal sealed class ClaimSignOnDomainHandler(ITenantSignOns providers, ISignOnDomains domains) : IOperationHandler<ClaimSignOnDomain, SignOnDomainClaim>
{
    public async Task<Result<SignOnDomainClaim>> HandleAsync(ClaimSignOnDomain operation, OperationContext context, CancellationToken ct)
    {
        if (SignOnDomain.Canonical(operation.Domain) is not { } name)
        {
            return Error.Validation("sign_on.domain_invalid", "That isn't a domain name.");
        }
        if (await providers.FindAsync(operation.Provider, ct) is null)
        {
            return Error.NotFound("sign_on.provider_missing", "Configure the provider before claiming a domain for it.");
        }
        if (await domains.FindClaimingAsync(operation.Tenant, name, ct) is not { } claim)
        {
            claim = SignOnDomain.Claim(context.NewId(), operation.Tenant, operation.Provider, name);
            domains.Add(claim);
        }
        else if (claim.Provider != operation.Provider)
        {
            return Error.Conflict("sign_on.domain_claimed", "The tenant claimed that domain for another of its providers.");
        }
        return SignOnDomains.View(claim);
    }
}

// begin-snippet: sign-on-domain-verify-handler
internal sealed class VerifySignOnDomainHandler(ISignOnDomains domains, IDomainProofs proofs) : IOperationHandler<VerifySignOnDomain, SignOnDomainClaim>
{
    public async Task<Result<SignOnDomainClaim>> HandleAsync(VerifySignOnDomain operation, OperationContext context, CancellationToken ct)
    {
        if (SignOnDomain.Canonical(operation.Domain) is not { } name || await domains.FindAsync(name, ct) is not { } claim)
        {
            return Error.NotFound("sign_on.domain_unclaimed", "Claim the domain first.");
        }
        if (!claim.Verified)
        {
            if (!await proofs.PublishedAsync(name, claim.Proof, ct))
            {
                return Error.Validation("sign_on.domain_unproven", "The domain's DNS doesn't publish the claim's proof yet.");
            }
            claim.Verify();
            // Another tenant's verified claim is a row this tenant can't read, so the index answers, as the claim is written.
            if (!await domains.KeepVerifiedAsync(ct))
            {
                return Error.Conflict("sign_on.domain_taken", "That domain is already verified.");
            }
        }
        return SignOnDomains.View(claim);
    }
}
// end-snippet
