namespace Levee.IntegrationTests;

public sealed record WhoIs(string Kind, string Subject, string? Scope);

/// <summary>Who the Host made the caller, from what anyone signed in may ask.</summary>
[Operation("identity.whoami", "signed-in", Unscoped = true)]
public sealed record WhoAmI : IOperation<WhoIs>;

internal sealed class WhoAmIHandler : IOperationHandler<WhoAmI, WhoIs>
{
    public Task<Result<WhoIs>> HandleAsync(WhoAmI operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<WhoIs>>(new WhoIs(context.Principal.GetType().Name, context.Principal.Subject, (context.Principal as IScopedPrincipal)?.ScopeKey));
}

/// <summary>A tenant's read in one scope key: a client's own, and nobody else's.</summary>
[Operation("identity.tenant_read", "integration")]
public sealed record TenantRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class TenantReadHandler : IOperationHandler<TenantRead, string>
{
    public Task<Result<string>> HandleAsync(TenantRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key!);
}

/// <summary>
/// A client only in the scope key it was registered for, whole (its mode too); anyone signed in may ask who they are; a
/// member's notes as membership holds them.
/// </summary>
[Refuses("access.denied")]
internal sealed class IdentityAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("signed-in", Person or Integration or Backoffice) when request.Scope.Unscoped => null,
            ("integration", Integration client) when request.Scope.Key == client.ScopeKey => null,
            (_, Person) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>What anyone may ask, with no sign-in at all.</summary>
[Operation("identity.ping", "anyone", Unscoped = true)]
public sealed record AnonymousPing : IOperation<string>;

internal sealed class AnonymousPingHandler : IOperationHandler<AnonymousPing, string>
{
    public Task<Result<string>> HandleAsync(AnonymousPing operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Principal.Kind.ToString());
}

/// <summary>An app with no sign-in: anyone, in no one's scope, and nothing else.</summary>
[Refuses("access.denied")]
internal sealed class AnonymousAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request is { Operation.Access: "anyone", Scope: { Unscoped: true, Key: null } } ? null : Error.Forbidden("access.denied", "No."));
}
