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
            ("integration" or "keys", Integration client) when request.Scope.Key == client.ScopeKey => null,
            // Whatever the scope: what holds a credential's caller to its own scope key is then Levee's alone.
            ("anywhere", Integration or Backoffice) => null,
            ("anyone", _) when request.Scope is { Unscoped: true, Key: null } => null,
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

/// <summary>A key issued in a scope, limited to the access words asked for, answered once.</summary>
[Operation("identity.keys_issue", "keys", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueProbeKey(Guid Id, string Scope, IReadOnlyList<string> Access, DateTimeOffset? Expires = null) : IOperation<IssuedProbeKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

public sealed record IssuedProbeKey(Guid Id, string Prefix, [property: Secret] string Key);

internal sealed class IssueProbeKeyHandler(IApiKeys keys) : IOperationHandler<IssueProbeKey, IssuedProbeKey>
{
    public async Task<Result<IssuedProbeKey>> HandleAsync(IssueProbeKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueAsync(operation.Id, operation.Access, operation.Expires, ct);
        return issued.IsSuccess ? new IssuedProbeKey(issued.Value.Id, issued.Value.Prefix, issued.Value.Key) : issued.Error;
    }
}

[Operation("identity.keys_revoke", "keys", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeProbeKey(Guid Id, string Scope) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class RevokeProbeKeyHandler(IApiKeys keys) : IOperationHandler<RevokeProbeKey, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeProbeKey operation, OperationContext context, CancellationToken ct) =>
        await keys.RevokeAsync(operation.Id, ct);
}

public sealed record ProbeKey(Guid Id, string Prefix, IReadOnlyList<string> Access, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

[Operation("identity.keys_list", "keys")]
public sealed record ListProbeKeys(string Scope) : IOperation<IReadOnlyList<ProbeKey>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ListProbeKeysHandler(IApiKeys keys) : IOperationHandler<ListProbeKeys, IReadOnlyList<ProbeKey>>
{
    public async Task<Result<IReadOnlyList<ProbeKey>>> HandleAsync(ListProbeKeys operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProbeKey>>.Success([.. (await keys.ListAsync(ct)).Select(k => new ProbeKey(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt))]);
}

/// <summary>A read the policy grants a credential in any scope: Levee alone holds it to its own.</summary>
[Operation("identity.any_read", "anywhere")]
public sealed record AnyRead(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class AnyReadHandler : IOperationHandler<AnyRead, string>
{
    public Task<Result<string>> HandleAsync(AnyRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key!);
}
