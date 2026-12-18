using Levee;

namespace Examples.Contracts;

// A sign-in code's text, as its email is sent.
[Operation("sign_in.send_text_code", "sign-in", Summary = "Texts a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInText([property: Personal] string To, [property: Secret] string Code, DateTimeOffset Expires, [property: Personal] string SendId)
    : IOperation<Unit>;

// begin-snippet: sign-in-operations
// A sign-in code's delivery: the app's own, sent by Levee as the system: the address personal, the code a secret the
// audit never keeps, the send id made where sign-in composes.
[Operation("sign_in.send_email_code", "sign-in", Summary = "Emails a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInEmail([property: Personal] string To, [property: Secret] string Code, DateTimeOffset Expires, [property: Personal] string SendId)
    : IOperation<Unit>;

// A guest's work kept: sent once, in the guest's own partition, as it becomes a member.
[Operation("sign_in.keep_guest_work", "sign-in", Summary = "Moves what a guest made to the member it became.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}
// end-snippet

// begin-snippet: sign-in-decision
// Who signs into which web, as what: asked by Levee as the system as someone signs into a client, and again for every token
// it issues, so what it reads is read each time, never kept. Granted: the platform's staff grant holds them; Belongs: a
// membership, or an invitation to one.
[Operation("sign_in.decide", "sign-in", Summary = "Decides who signs into which web, and as what.", Internal = true, Unscoped = true)]
public sealed record DecideSignIn(string Subject, string Client, bool Guest, bool ThirdParty, bool Granted = false, bool Belongs = false) : IOperation<SignInAs>;
// end-snippet

// begin-snippet: staff-grant
// The platform's grants of staff: to one address, or to every verified email at a domain. Whoever one matches as they sign
// in is staff where the sign-in decision admits them, held to the grant from then on.
[Operation("staff.grant", "platform-admin", Summary = "Grants staff to an email address.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaff([property: Personal] string Address) : IOperation<StaffGranted>;

[Operation("staff.grant_domain", "platform-admin", Summary = "Grants staff to every verified email at a domain.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaffDomain(string Domain) : IOperation<StaffGranted>;

public sealed record StaffGranted(Guid Grant);
// end-snippet

// begin-snippet: sign-out
// A person signed out: what the app keeps for that sign-in (its sid) ends with it. Sent once by Levee, as the system.
[Operation("sign_in.signed_out", "sign-in", Summary = "Ends what the app keeps for a sign-in that signed out.", Internal = true, Unscoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SignedOut(string Subject, string Session) : IOperation<Unit>;
// end-snippet

// begin-snippet: supplied-scheme-read
// A tenant's single sign-on provider, read by its scheme's name wherever Levee needs it: its challenge, its callback, a
// login added, a way in counted. In the tenant's scope the name says, so a name saying another tenant reads nothing of
// this one's; null when there's none, or it was withdrawn.
[Operation("sign_on.provider", "sign-in", Summary = "Reads a tenant's single sign-on provider by its scheme's name.", Internal = true)]
public sealed record ReadSignOnProvider(string Scheme) : IOperation<SignOnProvider?>, IScopedOperation
{
    // A name of no tenant's has no scope, which the dispatcher refuses.
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Scheme) ?? "";
}

// Confidential where the tenant entered its client secret, which stays sealed on the provider's row and is never answered.
public sealed record SignOnProvider(string Scheme, string Organization, string Issuer, string ClientId, bool Confidential = false);
// end-snippet

// begin-snippet: address-route-read
// The scheme an address signs in by: its tenant's provider, where the domain it's at is one a tenant verified. Read across
// every tenant's domains, a platform read; null for an address no tenant routes, which signs in by its code as any other.
[Operation("sign_on.route", "sign-in", Summary = "Answers the single sign-on scheme an address signs in by, if any.", Internal = true, Platform = true)]
public sealed record RouteSignInAddress([property: Personal] string Address) : IOperation<string?>;
// end-snippet

// begin-snippet: supplied-vouch-read
// Whether a tenant's provider vouches for addresses at a domain: its tenant has verified that domain. Asked by Levee as the
// system each time a person's verified addresses are read, so a domain no longer verified holds from the next read; in the
// tenant's scope its scheme's name says. The domain alone, so nothing of the mailbox is kept.
[Operation("sign_on.vouches", "sign-in", Summary = "Answers whether a tenant's provider vouches for addresses at a domain.", Internal = true)]
public sealed record SignOnVouches(string Scheme, string Domain) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Scheme) ?? "";
}
// end-snippet

// begin-snippet: provisioned-sign-in
// A person signing in by their organization's provider made its member: sent by Levee as the system, in the organization's
// partition, once for each account and login, at the first sign-in after the login is theirs, and only once the
// organization vouches for the address its provider answered then.
[Operation("sign_on.member", "sign-in", Summary = "Makes a person signing in by their organization's provider its member.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProvisionSignOnMember(string Organization, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Organization;
}
// end-snippet

// begin-snippet: tenant-sign-on-configure
// A tenant's owner configures its own provider, in the tenant's scope: its row is the tenant's, isolated as the rest of it
// is. The client secret, where the provider issued one, is sealed on the row and never answered; the scheme's name is
// what the tenant registers its redirect URI under, /signin-external/<scheme>.
[Operation("sign_on.configure", "owner", Summary = "Configures the tenant's own single sign-on provider.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["sign_on.client_invalid", "sign_on.issuer_changed", "sign_on.issuer_invalid", "sign_on.provider_taken",
        "sign_on.tenant_unnamed"])]
public sealed record ConfigureSignOn(string Tenant, Guid Provider, string Issuer, string ClientId, [property: Secret] string? ClientSecret = null)
    : IOperation<SignOnConfigured>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record SignOnConfigured(string Scheme);
// end-snippet

// A tenant's owner claims a domain for its provider: the answer is the proof to publish at the domain, as a TXT record.
[Operation("sign_on.claim_domain", "owner", Summary = "Claims an email domain for the tenant's provider: the proof to publish in its DNS.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["sign_on.domain_claimed", "sign_on.domain_invalid", "sign_on.provider_missing"])]
public sealed record ClaimSignOnDomain(string Tenant, Guid Provider, string Domain) : IOperation<SignOnDomainClaim>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record SignOnDomainClaim(string Domain, string Proof, bool Verified);

// begin-snippet: sign-on-domain-verify
// Verifies the tenant's claim by the proof published at the domain: its addresses then sign in by the tenant's provider. One
// tenant verifies a domain; another's claim on it is refused, taken.
[Operation("sign_on.verify_domain", "owner", Summary = "Verifies a domain the tenant claimed, by the proof published in its DNS.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["sign_on.domain_unclaimed", "sign_on.domain_unproven", "sign_on.domain_taken"])]
public sealed record VerifySignOnDomain(string Tenant, string Domain) : IOperation<SignOnDomainClaim>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
