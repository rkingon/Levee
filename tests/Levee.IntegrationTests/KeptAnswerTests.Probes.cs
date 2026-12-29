using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;

namespace Levee.IntegrationTests;

/// <summary>A valuer whose lookups are billed and good for days: kept at the action.</summary>
[Provider("valuer")]
internal sealed class ValuerApi(ProviderClient<ValuerApi> valuer)
{
    [ProviderAction("value", Acts.Reads, Billed = true, Keeps = true)]
    public Task<Result<Valued>> ValueAsync(string address, CancellationToken ct) =>
        valuer.SendAsync(Value(address), static reply => reply.Read<Valued>().KeepFor(TimeSpan.FromDays(7)), ct);

    [ProviderAction("value.fresh", Acts.Reads, Billed = true, Keeps = true)]
    public Task<Result<Valued>> FreshValueAsync(string address, CancellationToken ct, bool fresh = true) =>
        valuer.SendAsync(fresh ? Value(address).Fresh() : Value(address), static reply => reply.Read<Valued>().KeepFor(TimeSpan.FromDays(7)), ct);

    public Task<Result<Valued>> ValueFreshlyKeptAsync(string address, CancellationToken ct) => FreshValueAsync(address, ct, fresh: false);

    public Task<Result<Unit>> ForgetAsync(string address, CancellationToken ct) => valuer.ForgetAsync(nameof(ValueAsync), Value(address), ct);

    public Task<Result<Unit>> ForgetAllAsync(CancellationToken ct) => valuer.ForgetAsync(ct);

    private static ProviderRequest Value(string address) => ProviderRequest.Get($"values/{Uri.EscapeDataString(address)}");
}

internal sealed record Valued(string Address, decimal Value);

/// <summary>The valuer's wire: each address valued at the next value it's handed, counting what's sent.</summary>
internal sealed class ValuerWire : HttpMessageHandler
{
    private int _value = 100;

    public ConcurrentQueue<string> Sent { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.Split('/')[^1]);
        Sent.Enqueue(address);
        var value = Interlocked.Increment(ref _value);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"address":"{{address}}","value":{{value}}}""", Encoding.UTF8, "application/json"),
        });
    }
}

[Operation("probe.value_read", "member")]
public sealed record ReadValue(string Tenant, string Address) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadValueHandler(ValuerApi valuer) : IOperationHandler<ReadValue, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadValue operation, OperationContext context, CancellationToken ct) =>
        (await valuer.ValueAsync(operation.Address, ct)).Map(v => v.Value);
}

/// <summary>A lead taken in with its valuation: a write that asks the valuer.</summary>
[Operation("probe.value_in_write", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ValueInWrite(string Tenant, string Address) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ValueInWriteHandler(ValuerApi valuer) : IOperationHandler<ValueInWrite, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ValueInWrite operation, OperationContext context, CancellationToken ct) =>
        (await valuer.ValueAsync(operation.Address, ct)).Map(v => v.Value);
}

/// <summary>Forgets one address's valuation, then refuses where asked: the forget rolls back with it.</summary>
[Operation("probe.value_forget", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record ForgetValue(string Tenant, string Address, bool Refuse) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ForgetValueHandler(ValuerApi valuer) : IOperationHandler<ForgetValue, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ForgetValue operation, OperationContext context, CancellationToken ct)
    {
        var forgot = await valuer.ForgetAsync(operation.Address, ct);
        return !forgot.IsSuccess ? forgot : operation.Refuse ? Error.Validation("probe.refused", "Refused after forgetting.") : Unit.Value;
    }
}

/// <summary>Forgets every valuation kept under the valuer's own credential in the tenant.</summary>
[Operation("probe.value_forget_all", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ForgetValues(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ForgetValuesHandler(ValuerApi valuer) : IOperationHandler<ForgetValues, Unit>
{
    public Task<Result<Unit>> HandleAsync(ForgetValues operation, OperationContext context, CancellationToken ct) => valuer.ForgetAllAsync(ct);
}

/// <summary>A write in the tenant that changes nothing of the valuer's: audited, so it moves the partition's generation.</summary>
[Operation("probe.value_touch", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record TouchValues(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TouchValuesHandler : IOperationHandler<TouchValues, Unit>
{
    public Task<Result<Unit>> HandleAsync(TouchValues operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

/// <summary>A write of no tenant's: it moves the generation every scope shares.</summary>
[Operation("probe.value_touch_platform", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record TouchPlatform : IOperation<Unit>;

internal sealed class TouchPlatformHandler : IOperationHandler<TouchPlatform, Unit>
{
    public Task<Result<Unit>> HandleAsync(TouchPlatform operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
}

/// <summary>Forgets the tenant's valuations, then asks one afresh, in one write: the fresh answer is answered and kept nowhere it could be read.</summary>
[Operation("probe.value_forget_then_fresh", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ForgetThenFresh(string Tenant, string Address) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ForgetThenFreshHandler(ValuerApi valuer) : IOperationHandler<ForgetThenFresh, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ForgetThenFresh operation, OperationContext context, CancellationToken ct)
    {
        var forgot = await valuer.ForgetAllAsync(ct);
        return !forgot.IsSuccess ? forgot.Error : (await valuer.FreshValueAsync(operation.Address, ct)).Map(v => v.Value);
    }
}

/// <summary>In one read, asks an address afresh twice, then as usual: answered the last fresh answer, whatever its snapshot still reads.</summary>
[Operation("probe.value_fresh_twice", "member")]
public sealed record FreshTwiceThenRead(string Tenant, string Address) : IOperation<decimal[]>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class FreshTwiceThenReadHandler(ValuerApi valuer) : IOperationHandler<FreshTwiceThenRead, decimal[]>
{
    public async Task<Result<decimal[]>> HandleAsync(FreshTwiceThenRead operation, OperationContext context, CancellationToken ct)
    {
        var first = await valuer.FreshValueAsync(operation.Address, ct);
        var second = await valuer.FreshValueAsync(operation.Address, ct);
        var after = await valuer.ValueFreshlyKeptAsync(operation.Address, ct);
        return first.IsSuccess && second.IsSuccess && after.IsSuccess ? new[] { first.Value.Value, second.Value.Value, after.Value.Value } : Error.Internal("A send failed.");
    }
}
