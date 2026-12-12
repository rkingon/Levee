using Levee;

namespace Examples.Application;

public sealed record SignInRoute(string? Scheme);

/// <summary>A module's read in its own word, sent by the Host as the module's system before anyone signs in.</summary>
[Operation("sso.route", "sso", Summary = "Which sign-in an address's domain is routed to.", Internal = true, Unscoped = true)]
public sealed record RouteSignIn(string Domain) : IOperation<SignInRoute>;

internal sealed class RouteSignInHandler : IOperationHandler<RouteSignIn, SignInRoute>
{
    public Task<Result<SignInRoute>> HandleAsync(RouteSignIn operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SignInRoute>>(new SignInRoute(null));
}

// begin-snippet: module-grants
internal sealed class SingleSignOnGrants : IAccessGrants
{
    public IReadOnlyCollection<string> Words => ["sso"];

    // The module's own system, in no one's scope: what the Host sends as SystemPrincipal("examples.sso").
    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal { Subject: "examples.sso" } && request.Scope is { Unscoped: true, Key: null });
}
// end-snippet
