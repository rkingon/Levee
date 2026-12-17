using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>A key the platform issues at the scope key, or the holder in one, its operation names.</summary>
[Operation("identity.named_key_issue", "platform-credentials", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record NamedKeyIssue(Guid Id, string Scope, string? Holder, IReadOnlyList<string> Access) : IOperation<IssuedProbeKey>;

internal sealed class NamedKeyIssueHandler(IApiKeys keys) : IOperationHandler<NamedKeyIssue, IssuedProbeKey>
{
    public async Task<Result<IssuedProbeKey>> HandleAsync(NamedKeyIssue operation, OperationContext context, CancellationToken ct)
    {
        var target = operation.Holder is { } holder ? CredentialTarget.HolderIn(operation.Scope, holder) : CredentialTarget.Scope(operation.Scope);
        var issued = await keys.IssueAsync(target, operation.Id, operation.Access, null, ct);
        return issued.IsSuccess ? new IssuedProbeKey(issued.Value.Id, issued.Value.Prefix, issued.Value.Key) : issued.Error;
    }
}

[Operation("identity.named_key_revoke", "platform-credentials", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record NamedKeyRevoke(Guid Id, string Scope, string? Holder) : IOperation<bool>;

internal sealed class NamedKeyRevokeHandler(IApiKeys keys) : IOperationHandler<NamedKeyRevoke, bool>
{
    public async Task<Result<bool>> HandleAsync(NamedKeyRevoke operation, OperationContext context, CancellationToken ct) =>
        await keys.RevokeAsync(operation.Holder is { } holder ? CredentialTarget.HolderIn(operation.Scope, holder) : CredentialTarget.Scope(operation.Scope), operation.Id, ct);
}

[Operation("identity.named_key_list", "platform-credentials", Platform = true)]
public sealed record NamedKeyList(string Scope, string? Holder) : IOperation<IReadOnlyList<Guid>>;

internal sealed class NamedKeyListHandler(IApiKeys keys) : IOperationHandler<NamedKeyList, IReadOnlyList<Guid>>
{
    public async Task<Result<IReadOnlyList<Guid>>> HandleAsync(NamedKeyList operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<Guid>>.Success([.. (await keys.ListAsync(
            operation.Holder is { } holder ? CredentialTarget.HolderIn(operation.Scope, holder) : CredentialTarget.Scope(operation.Scope), ct))
            .Where(k => k.RevokedAt is null).Select(k => k.Id)]);
}

/// <summary>A client the platform registers at the scope key or the parent its operation names.</summary>
[Operation("identity.named_client_issue", "platform-credentials", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record NamedClientIssue(Guid Id, string? Scope, string? Parent, IReadOnlyList<string> Access) : IOperation<string>;

internal sealed class NamedClientIssueHandler(IRegisteredClients clients) : IOperationHandler<NamedClientIssue, string>
{
    public async Task<Result<string>> HandleAsync(NamedClientIssue operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Parent is { } parent ? CredentialTarget.AtParent(parent) : CredentialTarget.Scope(operation.Scope!), operation.Id,
            operation.Access, ct);
        return issued.IsSuccess ? issued.Value.ClientId : issued.Error;
    }
}

[Operation("identity.named_client_list", "platform-credentials", Platform = true)]
public sealed record NamedClientList(string? Scope, string? Parent) : IOperation<IReadOnlyList<string>>;

internal sealed class NamedClientListHandler(IRegisteredClients clients) : IOperationHandler<NamedClientList, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(NamedClientList operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<string>>.Success([.. (await clients.ListAsync(
            operation.Parent is { } parent ? CredentialTarget.AtParent(parent) : CredentialTarget.Scope(operation.Scope!), ct)).Select(c => c.ClientId)]);
}

/// <summary>A receipt for a key or a client, for the caller's own request.</summary>
[Operation("identity.receipt_issue", "platform-credentials", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReceiptIssue(Guid Request, bool Key, string? Scope, string? Holder, string? Parent, IReadOnlyList<string> Access, DateTimeOffset? Expires = null)
    : IOperation<Guid>;

internal sealed class ReceiptIssueHandler(IServiceProvider services) : IOperationHandler<ReceiptIssue, Guid>
{
    public async Task<Result<Guid>> HandleAsync(ReceiptIssue operation, OperationContext context, CancellationToken ct)
    {
        var target = operation.Parent is { } parent ? CredentialTarget.AtParent(parent)
            : operation.Holder is { } holder ? CredentialTarget.HolderIn(operation.Scope!, holder) : CredentialTarget.Scope(operation.Scope!);
        var receipt = await services.GetRequiredService<ICredentialReceipts>().IssueAsync(operation.Key ? ReceiptKind.ApiKey : ReceiptKind.RegisteredClient, target,
            operation.Request, operation.Access, operation.Expires, ct);
        return receipt.IsSuccess ? receipt.Value.Id : receipt.Error;
    }
}

[Operation("identity.receipt_pending", "platform-credentials", Platform = true, Internal = true)]
public sealed record ReceiptPending : IOperation<IReadOnlyList<Guid>>;

internal sealed class ReceiptPendingHandler(IServiceProvider services) : IOperationHandler<ReceiptPending, IReadOnlyList<Guid>>
{
    public async Task<Result<IReadOnlyList<Guid>>> HandleAsync(ReceiptPending operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<Guid>>.Success([.. (await services.GetRequiredService<ICredentialReceipts>().PendingAsync(ct)).Select(r => r.Id)]);
}

public sealed record RedeemedProbe(bool Key, Guid Id, string PublicId, [property: Secret] string Secret);

[Operation("identity.receipt_redeem", "platform-credentials", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReceiptRedeem(Guid Receipt) : IOperation<RedeemedProbe>;

internal sealed class ReceiptRedeemHandler(IServiceProvider services) : IOperationHandler<ReceiptRedeem, RedeemedProbe>
{
    public async Task<Result<RedeemedProbe>> HandleAsync(ReceiptRedeem operation, OperationContext context, CancellationToken ct)
    {
        var redeemed = await services.GetRequiredService<ICredentialReceipts>().RedeemAsync(operation.Receipt, ct);
        return redeemed.IsSuccess
            ? new RedeemedProbe(redeemed.Value.Kind == ReceiptKind.ApiKey, redeemed.Value.Id, redeemed.Value.PublicId, redeemed.Value.Secret)
            : redeemed.Error;
    }
}

[Operation("identity.receipt_cancel", "platform-credentials", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReceiptCancel(Guid Receipt) : IOperation<bool>;

internal sealed class ReceiptCancelHandler(IServiceProvider services) : IOperationHandler<ReceiptCancel, bool>
{
    public async Task<Result<bool>> HandleAsync(ReceiptCancel operation, OperationContext context, CancellationToken ct) =>
        await services.GetRequiredService<ICredentialReceipts>().CancelAsync(operation.Receipt, ct);
}
