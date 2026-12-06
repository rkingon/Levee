using System.Security.Claims;
using Examples.Composition;
using Examples.Contracts;
using Levee;

namespace Examples.Host;

// begin-snippet: principals
// Public, as a principal the Host's tests send as is.
public sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}

internal static class Authentication
{
    // Who the request runs as, from what the Host's authentication verified; null answers 401. The subject is kept in the
    // audit as it is, so it's an opaque id (the token's sub), never an email or a name.
    public static Principal? Principal(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return new AnonymousPrincipal();
        }
        if (http.User.FindFirstValue("sub") is not { } subject || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }
        if (http.User.IsInRole("operator"))
        {
            return new Operator(subject);
        }
        return http.User.FindFirstValue("tenant") is { } tenant && !string.IsNullOrWhiteSpace(tenant) ? new Member(subject, tenant) : null;
    }
}
// end-snippet

// begin-snippet: access-policy
[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("member", Member m) when request.Scope.Key == m.Tenant => null, // a member, in their own tenant only
            ("member" or "owner", Person) => null, // a person signed in: the database holds them to the tenants they belong to, by role
            ("person", Person) => null, // what any person may do before they belong: found a tenant, answer an invitation
            ("member", TenantClient c) when request.Scope.Key == c.ScopeKey => null, // a tenant's server, in its own scope key, mode and all
            ("platform-admin", BackOffice) when request.Scope.Platform => null,
            ("member", WebhookConnection c) when request.Input is CreateNote && request.Scope.Key == c.Tenant => null, // a webhook, its one write
            ("platform-admin", Operator) when request.Scope.Platform => null,
            ("webhook", ConnectionUnderParent { Source: "texts" }) => null, // the database holds an organization's line to its own projects
            ("acme-events", ConnectionInScope { Source: "acme-events" } c) when request.Scope.Key == c.Scope => null, // a tenant's connection, in its own scope
            ("system", SystemPrincipal) => null, // the platform's own work, sent only by code where the app composes
            ("sign-in", SystemPrincipal { Subject: "levee.identity" }) => null, // the codes sign-in sends, and a guest's work it keeps
            ("member", Guest) => null, // a guest: the dispatcher holds it to its own partition
            // The forecast backfill's runs, as the platform that started it: its pages, then each household's read and publish
            // in that household's tenant, and nothing else a member may do.
            ("system", JobPrincipal { System: true }) when request.Input is QueueStaleForecasts => null,
            ("member", JobPrincipal { System: true }) when request.Input is ReadHousehold or PublishForecast => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });

    // What a caller's tools/list and GET /ops show: what some scope grants them, by the same words. It only hides; each call
    // is still AuthorizeAsync's.
    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult((operation.Access, principal) switch
        {
            ("member", Member or TenantClient) or ("member" or "owner" or "person", Person) or ("platform-admin", Operator or BackOffice) or ("webhook", ConnectionUnderParent) or ("acme-events", ConnectionInScope) or ("system", SystemPrincipal) or ("member", Guest) or ("anyone", _) => true,
            _ => false,
        });
}
// end-snippet
