namespace Levee.IntegrationTests;

/// <summary>A verified address as the probes answer it.</summary>
public sealed record HeldAddress([property: Personal] string Address, AddressKind Kind, AddressVerification Verification)
{
    public static IReadOnlyList<HeldAddress> Of(IEnumerable<VerifiedAddress> addresses) => [.. addresses.Select(a => new HeldAddress(a.Address, a.Kind, a.Verification))];
}

/// <summary>The caller's own verified addresses, typed.</summary>
[Operation("addresses.mine", "signed-in", Unscoped = true)]
public sealed record MyAddresses : IOperation<IReadOnlyList<HeldAddress>>;

internal sealed class MyAddressesHandler(ICallerAddresses addresses) : IOperationHandler<MyAddresses, IReadOnlyList<HeldAddress>>
{
    public async Task<Result<IReadOnlyList<HeldAddress>>> HandleAsync(MyAddresses operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<HeldAddress>>.Success(HeldAddress.Of(await addresses.MineAsync(ct)));
}

/// <summary>The same read, kept: refused, since what verifies an address commits in no partition.</summary>
[Operation("addresses.mine_kept", "signed-in", Unscoped = true)]
[Cached(Seconds = 60)]
public sealed record MyAddressesKept : IOperation<IReadOnlyList<HeldAddress>>;

internal sealed class MyAddressesKeptHandler(ICallerAddresses addresses) : IOperationHandler<MyAddressesKept, IReadOnlyList<HeldAddress>>
{
    public async Task<Result<IReadOnlyList<HeldAddress>>> HandleAsync(MyAddressesKept operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<HeldAddress>>.Success(HeldAddress.Of(await addresses.MineAsync(ct)));
}

/// <summary>A read kept for everyone that sends the uncached one: refused as it's sent from inside.</summary>
[Operation("addresses.mine_shared", "signed-in", Unscoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record MyAddressesShared : IOperation<IReadOnlyList<HeldAddress>>;

internal sealed class MyAddressesSharedHandler(Dispatcher dispatcher) : IOperationHandler<MyAddressesShared, IReadOnlyList<HeldAddress>>
{
    public async Task<Result<IReadOnlyList<HeldAddress>>> HandleAsync(MyAddressesShared operation, OperationContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new MyAddresses(), context.Principal, ct);
}

public sealed record HeldBy(string? Subject);

/// <summary>Who holds an address confirmed, for the platform's own work.</summary>
[Operation("addresses.holder", "staff-admin", Platform = true, Internal = true)]
public sealed record AddressHolderOf([property: Personal] string Address) : IOperation<HeldBy>;

internal sealed class AddressHolderOfHandler(IAddressHolders holders) : IOperationHandler<AddressHolderOf, HeldBy>
{
    public async Task<Result<HeldBy>> HandleAsync(AddressHolderOf operation, OperationContext context, CancellationToken ct) =>
        new HeldBy(await holders.HolderAsync(operation.Address, ct));
}

/// <summary>The same lookup from a platform operation its clients are generated for: refused.</summary>
[Operation("addresses.holder_listed", "staff-admin", Platform = true)]
public sealed record ListedAddressHolderOf([property: Personal] string Address) : IOperation<HeldBy>;

internal sealed class ListedAddressHolderOfHandler(IAddressHolders holders) : IOperationHandler<ListedAddressHolderOf, HeldBy>
{
    public async Task<Result<HeldBy>> HandleAsync(ListedAddressHolderOf operation, OperationContext context, CancellationToken ct) =>
        new HeldBy(await holders.HolderAsync(operation.Address, ct));
}

/// <summary>A caller of no kind Levee's sign-in makes, whatever it says of itself.</summary>
public sealed record Outsider(string Subject, bool Operator = false) : Principal(Subject)
{
    public override SubjectKind Kind => Operator ? SubjectKind.Operator : SubjectKind.User;
}

/// <summary>A policy granting everything, so what holds a caller is Levee's alone.</summary>
internal sealed class GrantingEverything : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>A stream whose handler sends the caller's own read for each item: -1 where it's refused.</summary>
[Operation("addresses.stream", "signed-in", Unscoped = true)]
public sealed record WatchAddresses : ISubscription<int>;

internal sealed class WatchAddressesHandler(Dispatcher dispatcher) : ISubscriptionHandler<WatchAddresses, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchAddresses subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var read = await dispatcher.SendAsync(new MyAddresses(), context.Principal, ct);
        yield return read.IsSuccess ? read.Value.Count : -1;
    }
}

/// <summary>A read kept for everyone that reads the stream above: what the stream sends is part of the kept read.</summary>
[Operation("addresses.streamed_shared", "signed-in", Unscoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record StreamedShared : IOperation<int>;

internal sealed class StreamedSharedHandler(Dispatcher dispatcher) : IOperationHandler<StreamedShared, int>
{
    public async Task<Result<int>> HandleAsync(StreamedShared operation, OperationContext context, CancellationToken ct)
    {
        var stream = await dispatcher.SubscribeAsync(new WatchAddresses(), context.Principal, ct);
        await foreach (var count in stream.Value.WithCancellation(ct))
        {
            return count;
        }
        return 0;
    }
}
