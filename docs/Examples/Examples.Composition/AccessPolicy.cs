using Examples.Contracts;
using Levee;

namespace Examples.Composition;

// begin-snippet: principals
// The callers the Host's own delegate makes (Authentication.Principal): internal, as Composition exposes only its
// registration (LEVEE014), and the Host and the tests see them (InternalsVisibleTo).
internal sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}
// end-snippet

// begin-snippet: verified-person
// A person as the Host's delegate makes them from another provider's token: their email where the token says the provider
// verified it (email_verified), null where it doesn't.
internal sealed record ProvidedPerson(string Subject, [property: Personal] string? VerifiedEmail) : Principal(Subject), IMemberPrincipal;
// end-snippet

// begin-snippet: access-policy
[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            // A person's own account, closed or deleted by that person alone: no delegate, client or owner of another tenant.
            (_, var caller) when request.Input is CloseAccount or DeleteAccount => caller is Person p && request.Scope.Key == p.Subject ? null
                : Error.Forbidden("access.denied", "An account is closed by its own person."),
            ("member", Member m) when request.Scope.Key == m.Tenant => null, // a member, in their own tenant only
            ("member" or "owner", Person) => null, // a person signed in: the database holds them to the tenants they belong to, by role
            ("person", Person) => null, // what any person may do before they belong: found a tenant, answer an invitation
            ("account", Person p) when request.Scope.Key == p.Subject => null, // their own account, never another's
            ("member", TenantClient c) when request.Scope.Key == c.ScopeKey => null, // a tenant's server, in its own scope key, mode and all
            ("member", OrganizationClient) => null, // an organization's server: the database holds it to the projects under its organization
            ("platform-admin", BackOffice) when request.Scope.Platform => null,
            ("member", WebhookConnection c) when request.Input is CreateNote && request.Scope.Key == c.Tenant => null, // a webhook, its one write
            // begin-snippet: share-link-grant
            ("member", NoteLink link) when request.Input is GetNote shared && shared.Id == link.Note && request.Scope.Key == link.Tenant => null, // a share link, its one note
            // end-snippet
            ("platform-admin", Operator or Staff) when request.Scope.Platform => null, // the platform's staff, however they signed in
            ("platform-admin", StaffConnection) when request.Scope.Platform => null, // a client staff connected: the dispatcher holds it to the words they selected
            // begin-snippet: admin-policy
            // Levee's own administration, to the staff and the clients they connect: a read's word apart from a write's, and nothing but staff passes its gate.
            ("levee.directory.read" or "levee.credentials.read" or "levee.jobs.read" or "levee.deliveries.read" or "levee.audit.read" or "levee.events.read", Staff or StaffConnection) => null,
            ("levee.directory.write" or "levee.credentials.write" or "levee.jobs.write" or "levee.deliveries.write" or "levee.events.write", Staff or StaffConnection) => null,
            // end-snippet
            ("webhook", ConnectionUnderParent { Source: "texts" }) => null, // the database holds an organization's line to its own projects
            ("acme-events", ConnectionInScope { Source: "acme-events" or "acme-statements" or "acme-chat" or "acme-mail" or "acme-statuses" } c) when request.Scope.Key == c.Scope => null, // a tenant's connection, in its own scope
            ("acme-payments", ConnectionInScope { Source: "acme-payments" } c) when request.Scope.Partition == c.Scope => null, // a tenant's connection, in any of its modes
            ("system", SystemPrincipal) => null, // the platform's own work, sent only by code where the app composes
            ("sign-in", SystemPrincipal { Subject: IdentitySender.Subject }) => null, // the codes sign-in sends, and a guest's work it keeps
            ("sign-in", ParentClientAdmitter) => null, // whether an organization's client gets a token, asked at that organization alone
            ("member", Guest) => null, // a guest: the dispatcher holds it to its own partition
            ("member", ConnectedApp) => null, // a member's consented app: the dispatcher holds it to its tenant and its words, and the member's role
            ("member" or "owner", ConnectedOrganizationApp) => null, // one connected to a whole organization: the database holds it to the member's membership there
            ("sign-in", ParentNamer) => null, // what an organization is called, asked at that organization alone
            // The estimate backfill's runs, as the platform that started it: its pages, then each campaign's read and publish in that
            // campaign's tenant, and nothing else a member may do.
            ("system", JobPrincipal { System: true }) when request.Input is QueueStaleEstimates => null,
            ("member", JobPrincipal { System: true }) when request.Input is ReadCampaign or PublishEstimate => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            // begin-snippet: webhooks-grant
            _ when request.ModuleGranted => null, // what a module grants: its own words, its sender's deliveries; an arm above refuses what it grants
            // end-snippet
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });

    // begin-snippet: access-policy-lists
    // What a caller's tools/list and GET /ops show: what some scope grants them, by the same words. It only hides; each call
    // is still AuthorizeAsync's.
    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult((operation.Access, principal) switch
        {
            ("member", Member or TenantClient or OrganizationClient or ConnectedApp) or ("member" or "owner", ConnectedOrganizationApp) or ("member" or "owner" or "person" or "account", Person) or ("platform-admin", Operator or Staff or StaffConnection or BackOffice) or ("webhook", ConnectionUnderParent) or ("acme-events" or "acme-payments", ConnectionInScope) or ("system", SystemPrincipal) or ("member", Guest) or ("anyone", _) => true,
            // Levee's own administration, listed to whom the policy grants it: the dispatcher still shows it to staff alone.
            (var word, Staff or StaffConnection) when word.StartsWith("levee.", StringComparison.Ordinal) => true,
            _ => false,
        });
    // end-snippet
}
// end-snippet
