using Levee.Admin;

// The operations API access contributes to Levee's administration, handled here.
[assembly: Levee.LeveeHandles(typeof(ListKeys))]
[assembly: Levee.LeveeHandles(typeof(IssueKey))]
[assembly: Levee.LeveeHandles(typeof(RevokeKey))]
[assembly: Levee.LeveeHandles(typeof(ListClients))]
[assembly: Levee.LeveeHandles(typeof(IssueClient))]
[assembly: Levee.LeveeHandles(typeof(RevokeClient))]
[assembly: Levee.LeveeHandles(typeof(ChangeClientAccess))]
[assembly: Levee.LeveeHandles(typeof(PendingCredentials))]
[assembly: Levee.LeveeHandles(typeof(RedeemCredential))]
[assembly: Levee.LeveeHandles(typeof(CancelCredential))]

namespace Levee.ApiAccess;

internal static class AdminTargets
{
    public static Result<CredentialTarget> Key(string scopeKey, string? holder) =>
        string.IsNullOrWhiteSpace(scopeKey) || (holder is not null && string.IsNullOrWhiteSpace(holder))
            ? Error.Validation(LeveeErrors.InvalidInput, "A key is named by its scope key, whole, and a holder there that isn't blank, if any.")
            : holder is null ? CredentialTarget.Scope(scopeKey) : CredentialTarget.HolderIn(scopeKey, holder);

    public static Result<CredentialTarget> Client(string? scopeKey, string? organization) =>
        (string.IsNullOrWhiteSpace(scopeKey), string.IsNullOrWhiteSpace(organization)) switch
        {
            (false, true) => CredentialTarget.Scope(scopeKey!),
            (true, false) => CredentialTarget.AtParent(organization!),
            _ => Error.Validation(LeveeErrors.InvalidInput, "A client is named by its scope key or its organization: one of the two."),
        };

    public static string Kind(ReceiptKind kind) => kind == ReceiptKind.ApiKey ? "api_key" : "registered_client";

    public static CredentialAsked Asked(CredentialReceipt receipt) => new(receipt.Id, receipt.RedeemBy);
}

internal sealed class ListKeysHandler(IApiKeys keys) : IOperationHandler<ListKeys, IReadOnlyList<KeyListed>>
{
    public async Task<Result<IReadOnlyList<KeyListed>>> HandleAsync(ListKeys operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Key(operation.ScopeKey, operation.Holder);
        return !target.IsSuccess ? target.Error : Result<IReadOnlyList<KeyListed>>.Success([.. (await keys.ListAsync(target.Value, ct))
            .Select(k => new KeyListed(k.Id, k.Prefix, k.Access, k.IssuedBy, k.IssuedAt, k.ExpiresAt, k.RevokedAt, k.LastUsedAt, k.Holder))]);
    }
}

internal sealed class IssueKeyHandler(ICredentialReceipts receipts) : IOperationHandler<IssueKey, CredentialAsked>
{
    public async Task<Result<CredentialAsked>> HandleAsync(IssueKey operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Key(operation.ScopeKey, operation.Holder);
        if (!target.IsSuccess)
        {
            return target.Error;
        }
        var receipt = await receipts.IssueAsync(ReceiptKind.ApiKey, target.Value, operation.Request, operation.Access ?? [], operation.ExpiresAt, ct);
        return receipt.IsSuccess ? AdminTargets.Asked(receipt.Value) : receipt.Error;
    }
}

internal sealed class RevokeKeyHandler(IApiKeys keys) : IOperationHandler<RevokeKey, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeKey operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Key(operation.ScopeKey, operation.Holder);
        return target.IsSuccess ? await keys.RevokeAsync(target.Value, operation.Id, ct) : target.Error;
    }
}

internal sealed class ListClientsHandler(IRegisteredClients clients) : IOperationHandler<ListClients, IReadOnlyList<ClientListed>>
{
    public async Task<Result<IReadOnlyList<ClientListed>>> HandleAsync(ListClients operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Client(operation.ScopeKey, operation.Organization);
        return !target.IsSuccess ? target.Error : Result<IReadOnlyList<ClientListed>>.Success([.. (await clients.ListAsync(target.Value, ct))
            .Select(c => new ClientListed(c.Id, c.ClientId, c.Access, c.IssuedBy, c.IssuedAt, c.State switch
            {
                RegisteredClientState.Active => "active",
                RegisteredClientState.Revoked => "revoked",
                RegisteredClientState.AwaitingHandOver => "awaiting_hand_over",
                _ => "pending",
            }))]);
    }
}

internal sealed class IssueClientHandler(ICredentialReceipts receipts) : IOperationHandler<IssueClient, CredentialAsked>
{
    public async Task<Result<CredentialAsked>> HandleAsync(IssueClient operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Client(operation.ScopeKey, operation.Organization);
        if (!target.IsSuccess)
        {
            return target.Error;
        }
        var receipt = await receipts.IssueAsync(ReceiptKind.RegisteredClient, target.Value, operation.Request, operation.Access ?? [], null, ct);
        return receipt.IsSuccess ? AdminTargets.Asked(receipt.Value) : receipt.Error;
    }
}

internal sealed class RevokeClientHandler(IRegisteredClients clients) : IOperationHandler<RevokeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeClient operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Client(operation.ScopeKey, operation.Organization);
        return target.IsSuccess ? await clients.RevokeAsync(target.Value, operation.Id, ct) : target.Error;
    }
}

internal sealed class ChangeClientAccessHandler(IRegisteredClients clients) : IOperationHandler<ChangeClientAccess, bool>
{
    public async Task<Result<bool>> HandleAsync(ChangeClientAccess operation, OperationContext context, CancellationToken ct)
    {
        var target = AdminTargets.Client(operation.ScopeKey, operation.Organization);
        return target.IsSuccess ? await clients.ChangeAccessAsync(target.Value, operation.Id, operation.Add ?? [], operation.Remove ?? [], ct) : target.Error;
    }
}

internal sealed class PendingCredentialsHandler(ICredentialReceipts receipts) : IOperationHandler<PendingCredentials, IReadOnlyList<CredentialPending>>
{
    public async Task<Result<IReadOnlyList<CredentialPending>>> HandleAsync(PendingCredentials operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<CredentialPending>>.Success([.. (await receipts.PendingAsync(ct))
            .Select(r => new CredentialPending(r.Id, AdminTargets.Kind(r.Kind), r.Target.ToString(), r.Access, r.ExpiresAt, r.Client, r.RedeemBy))]);
}

internal sealed class RedeemCredentialHandler(ICredentialReceipts receipts) : IOperationHandler<RedeemCredential, CredentialTaken>
{
    public async Task<Result<CredentialTaken>> HandleAsync(RedeemCredential operation, OperationContext context, CancellationToken ct)
    {
        var redeemed = await receipts.RedeemAsync(operation.Receipt, ct);
        return redeemed.IsSuccess
            ? new CredentialTaken(AdminTargets.Kind(redeemed.Value.Kind), redeemed.Value.Id, redeemed.Value.PublicId, redeemed.Value.Secret)
            : redeemed.Error;
    }
}

internal sealed class CancelCredentialHandler(ICredentialReceipts receipts) : IOperationHandler<CancelCredential, bool>
{
    public async Task<Result<bool>> HandleAsync(CancelCredential operation, OperationContext context, CancellationToken ct) =>
        await receipts.CancelAsync(operation.Receipt, ct);
}
