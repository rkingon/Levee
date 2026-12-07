using Levee;

namespace Examples.Composition;

// begin-snippet: signed-in-principals
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal). Internal: Composition exposes only its registration (LEVEE014), and the Host
// and the tests see them (InternalsVisibleTo).
[SignedIn(Caller.Person)] // a person: where they belong is their memberships, never a claim the token carries
internal sealed record Person(string Subject) : Principal(Subject), IMemberPrincipal;

// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued.
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;

[SignedIn(Caller.Platform)] // the platform's own back office, limited to what it was registered for
internal sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

[SignedIn(Caller.Guest)] // a visitor before it verifies: its own partition, its subject, and nothing else
internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

// A third-party client (an MCP connector) acting for a member: the one tenant and the words they consented to, and the client.
[SignedIn(Caller.Delegate)]
internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;
// end-snippet
