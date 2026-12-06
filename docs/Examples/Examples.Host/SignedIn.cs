using Levee;

namespace Examples.Host;

// begin-snippet: signed-in-principals
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal).
[SignedIn(Caller.Person)] // a person: where they belong is their memberships, never a claim the token carries
public sealed record Person(string Subject) : Principal(Subject), IMemberPrincipal;

[SignedIn(Caller.Client)] // a tenant's server, its client registered for one scope key, one mode of the tenant
public sealed record TenantClient(string Subject, string ScopeKey) : Principal(Subject), IScopedPrincipal;

[SignedIn(Caller.Platform)] // the platform's own back office
internal sealed record BackOffice(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}
// end-snippet
