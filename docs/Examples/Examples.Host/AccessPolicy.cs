using Levee;

namespace Examples.Host;

/// <summary>A member of one tenant, as the app's authentication establishes them.</summary>
public sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal static class Authentication
{
    public static Principal? Principal(HttpContext http) => new AnonymousPrincipal();
}

[Refuses("access.denied")]
internal sealed class AccessPolicy : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Operation.Access switch
        {
            "anyone" when request.Scope is { Unscoped: true, Key: null } => null,
            "member" when request.Principal is Member m && request.Scope.Key == m.Tenant => null,
            var access => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });
}
