using Levee;

namespace Examples.Host;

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
            var access => Error.Forbidden("access.denied", $"Nothing grants '{access}' here."),
        });
}
