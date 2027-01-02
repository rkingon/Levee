using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A member's connection at the vendor, made the first time and its consent begun.</summary>
[Operation("ending_oauth.connect", "ending_oauth.write", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ConnectEndingVendor(Guid Id, string Account) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class ConnectEndingVendorHandler(IVendorLinks links, IFlush flush, AuthorizationCode<ConsentDriveApi> consents)
    : IOperationHandler<ConnectEndingVendor, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectEndingVendor operation, OperationContext context, CancellationToken ct)
    {
        var link = VendorLink.Make(operation.Id, operation.Account, context.Principal.Subject, context.Scope.Holder);
        links.Add(link);
        await flush.FlushAsync(ct);
        return await consents.BeginAsync(link.Grant, ct);
    }
}

/// <summary>The consent's callback, finished once the connection is loaded and the test lets it past its gate, its unit of work open.</summary>
[Operation("ending_oauth.finish", "ending_oauth.write", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record FinishEndingVendor(Guid Id, OAuthConsentCallback Callback, string Gate) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;
}

internal sealed class FinishEndingVendorHandler(IVendorLinks links, AuthorizationCode<ConsentDriveApi> consents) : IOperationHandler<FinishEndingVendor, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FinishEndingVendor operation, OperationContext context, CancellationToken ct)
    {
        _ = await links.Links.SingleAsync(l => l.Id == operation.Id, ct);
        var gate = EndingGate.For(operation.Gate);
        gate.Reached.TrySetResult();
        await gate.Released.Task.WaitAsync(ct);
        return await consents.FinishAsync(operation.Callback, ct);
    }
}

/// <summary>The account closed by its own write, its connections removed at the ending as the migration declares them.</summary>
[Operation("ending_oauth.close", "ending_oauth.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseVendorAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseVendorAccountHandler(IMemberships memberships) : IOperationHandler<CloseVendorAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseVendorAccount operation, OperationContext context, CancellationToken ct)
    {
        var ended = await memberships.EndAsync(ct);
        return ended.IsSuccess ? Unit.Value : ended.Error;
    }
}
