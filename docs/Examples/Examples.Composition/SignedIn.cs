using Levee;

namespace Examples.Composition;

// begin-snippet: signed-in-principals
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal). Internal: Composition exposes only its registration (LEVEE014), and the Host
// and the tests see them (InternalsVisibleTo).
// A person: where they belong is their memberships, never a claim the token carries; and the provider's sign-in they came
// from (the token's sid), which a consent they give for one of the tenant's agents is held to.
[SignedIn(Caller.Person)]
internal sealed record Person(string Subject, string? SessionId = null) : Principal(Subject), IMemberPrincipal, ISessionPrincipal
{
    string ISessionPrincipal.SessionId => SessionId ?? "";
}

// begin-snippet: held-client
// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued; a key
// issued for one of the tenant's agents or sources, to that holder too ("" for the tenant's own).
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder)
    : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;
// end-snippet

[SignedIn(Caller.Platform)] // the platform's own back office, limited to what it was registered for
internal sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

[SignedIn(Caller.Guest)] // a visitor before it verifies: its own partition, its subject, and nothing else
internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

// The platform's own staff, where the app's sign-in decision says so: no membership, granted by the policy, recorded as an
// operator; and the provider's sign-in they came from (the token's sid).
[SignedIn(Caller.Staff)]
internal sealed record Staff(string Subject, string SessionId) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) acting for a member: the one tenant and the words they consented to, and the client.
[SignedIn(Caller.Delegate)]
internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

// A third-party client (an MCP connector) the platform's staff connected: no membership and no tenant, the words they
// selected, and the client; recorded as an operator, as they are.
[SignedIn(Caller.StaffDelegate)]
internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) a member connected to a whole organization: every project under it and its own level,
// each call held to their membership of it then, the words they consented to, and the client.
[SignedIn(Caller.ParentDelegate)]
internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

// An organization's server: each project under it a call names, held there by the database, and the access words it was issued.
[SignedIn(Caller.ParentClient)]
internal sealed record OrganizationClient(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;
// end-snippet
