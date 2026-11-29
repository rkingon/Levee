using System.Security.Claims;
using Levee;

namespace Examples.Host;

// begin-snippet: principals
internal sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject);

internal static class Authentication
{
    // Who the request runs as, from what the Host's authentication verified; null answers 401.
    public static Principal? Principal(HttpContext http) => http.User switch
    {
        { Identity.IsAuthenticated: false } => new AnonymousPrincipal(),
        var user when user.IsInRole("operator") => new Operator(user.FindFirstValue("sub")!),
        var user when user.FindFirstValue("tenant") is { } tenant => new Member(user.FindFirstValue("sub")!, tenant),
        _ => null,
    };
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
            ("platform-admin", Operator) when request.Scope.Platform => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
            var (access, _) => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });
}
// end-snippet
