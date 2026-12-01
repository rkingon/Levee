using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Levee.Caching;
using Levee.Generated;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Tests;

/// <summary>What a cached read costs: every factory run, by tenant and SKU, as a vendor would bill them.</summary>
internal sealed class PriceList
{
    public ConcurrentQueue<(string? Scope, string Sku)> Asked { get; } = new();

    public int Price { get; set; } = 100;

    public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<Result<int>> PriceAsync(string? scope, string sku)
    {
        Asked.Enqueue((scope, sku));
        var price = Price;
        if (Interlocked.Exchange(ref _gate, null) is { } gate)
        {
            Read.TrySetResult();
            await gate.Task;
        }
        return sku == "missing" ? Error.NotFound("price.missing", "No such SKU.") : price;
    }

    private TaskCompletionSource? _gate;

    /// <summary>Holds the next factory after it has read, until the answer is completed: a read paused between its query and its return.</summary>
    public TaskCompletionSource Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed record PriceOf(string Sku) : ICacheKey<int>;

[CacheKey(Shared = true)]
internal sealed record RateOf(string Currency) : ICacheKey<int>;

/// <summary>A price every mode of a tenant reads from what its partition shares.</summary>
[CacheKey(ByPartition = true)]
internal sealed record ModePriceOf(string Sku) : ICacheKey<int>;

internal sealed record CachedCustomer(string Name, [property: Personal] string Email);

internal sealed record CustomerOf(string Id) : ICacheKey<CachedCustomer>;

[CacheKey(ExpirySeconds = 60)]
internal sealed record ExpiringCustomerOf(string Id) : ICacheKey<CachedCustomer>;

[CacheKey(Shared = true, ByPartition = true)]
internal sealed record SharedByPartitionOf(string Id) : ICacheKey<int>;

/// <summary>Kept a second in this process, so another process's reads come back to the distributed store soon.</summary>
[CacheKey(ExpirySeconds = 60, LocalExpirySeconds = 1)]
internal sealed record QuickPriceOf(string Sku) : ICacheKey<int>;

/// <summary>A value whose member's type is decided as it's made: what its declaration can't say it holds.</summary>
internal sealed record Envelope(object Inner);

internal sealed record EnvelopeOf(string Id) : ICacheKey<Envelope>;

internal sealed record PairOf((string, string) Pair) : ICacheKey<int>;

internal sealed record FilteredOf(Dictionary<string, int> Filters) : ICacheKey<int>;

internal sealed record PricesOf(string Sku) : ICacheKey<List<int>>;

internal sealed record IssuedCredential(string Name, [property: Secret] string Token);

[CacheKey(ExpirySeconds = 60)]
internal sealed record CredentialOf(string Id) : ICacheKey<IssuedCredential>;

[Operation("probe.cache_price", "member", Errors = ["price.missing"])]
public sealed record CachePrice(string Tenant, string Sku) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cache_rate", "member")]
public sealed record CacheRate(string Tenant, string Currency) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Every tenant's price across the platform, read with the same key a tenant's read uses.</summary>
[Operation("probe.cache_platform_price", "platform", Platform = true)]
public sealed record CachePlatformPrice(string Sku) : IOperation<int>;

/// <summary>A price whose factory reads another key from the cache, as a port's read through a cached adapter would.</summary>
[Operation("probe.cache_nested", "member")]
public sealed record CacheNested(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cache_quick_price", "member")]
public sealed record CacheQuickPrice(string Tenant, string Sku) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.cache_quick_reprice", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CacheQuickReprice(string Tenant, int Price) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reads a key of the misuse's kind, its value made as the case says.</summary>
[Operation("probe.cache_shapes", "member")]
public sealed record CacheShapes(string Tenant, string Case, int Size = 0) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A write in one mode that changes a price every mode of its tenant reads.</summary>
[Operation("probe.cache_mode_reprice", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CacheModeReprice(string Tenant, string Sku) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reads a price kept by partition, or by the scope's whole key.</summary>
[Operation("probe.cache_mode_read", "member")]
public sealed record CacheModeRead(string Tenant, string Sku, bool ByPartition) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A write that changes a price: invalidated once it commits, and, when it fails, never.</summary>
[Operation("probe.cache_reprice", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["price.refused"])]
public sealed record CacheReprice(string Tenant, string Sku, int Price, bool All = false, bool Fail = false, bool ReadAfter = false)
    : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>An operator's change to one tenant's price.</summary>
[Operation("probe.cache_reprice_in", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record CacheRepriceIn(string Tenant, string Sku, int Price) : IOperation<Unit>;

/// <summary>Reads a price in a write: what it reads isn't kept.</summary>
[Operation("probe.cache_price_in_write", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CachePriceInWrite(string Tenant, string Sku) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reaches the cache however its case says, to show what's refused.</summary>
[Operation("probe.cache_misuse", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CacheMisuse(string Tenant, string Case) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CachePriceHandler(ICache cache, PriceList prices) : IOperationHandler<CachePrice, int>
{
    public Task<Result<int>> HandleAsync(CachePrice operation, OperationContext context, CancellationToken ct) =>
        cache.GetOrCreateAsync(new PriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct);
}

internal sealed class CachePlatformPriceHandler(ICache cache, PriceList prices) : IOperationHandler<CachePlatformPrice, int>
{
    public Task<Result<int>> HandleAsync(CachePlatformPrice operation, OperationContext context, CancellationToken ct) =>
        cache.GetOrCreateAsync(new PriceOf(operation.Sku), _ => prices.PriceAsync(null, operation.Sku), ct);
}

internal sealed class CacheNestedHandler(ICache cache, PriceList prices) : IOperationHandler<CacheNested, int>
{
    public Task<Result<int>> HandleAsync(CacheNested operation, OperationContext context, CancellationToken ct) =>
        cache.GetOrCreateAsync(new PriceOf("outer"),
            c => cache.GetOrCreateAsync(new RateOf("inner"), _ => prices.PriceAsync(context.Scope.Key, "inner"), c), ct);
}

internal sealed class CacheQuickPriceHandler(ICache cache, PriceList prices) : IOperationHandler<CacheQuickPrice, int>
{
    public Task<Result<int>> HandleAsync(CacheQuickPrice operation, OperationContext context, CancellationToken ct) =>
        cache.GetOrCreateAsync(new QuickPriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct);
}

internal sealed class CacheQuickRepriceHandler(ICache cache, PriceList prices) : IOperationHandler<CacheQuickReprice, Unit>
{
    public Task<Result<Unit>> HandleAsync(CacheQuickReprice operation, OperationContext context, CancellationToken ct)
    {
        prices.Price = operation.Price;
        cache.InvalidateAll<QuickPriceOf>();
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class CacheShapesHandler(ICache cache, PriceList prices) : IOperationHandler<CacheShapes, int>
{
    public async Task<Result<int>> HandleAsync(CacheShapes operation, OperationContext context, CancellationToken ct)
    {
        switch (operation.Case)
        {
            case "secret-inside":
                await cache.GetOrCreateAsync(new EnvelopeOf("1"), _ => Task.FromResult(new Envelope(new IssuedCredential("ci", "t0k3n"))), ct);
                return 0;
            case "personal-inside":
                await cache.GetOrCreateAsync(new EnvelopeOf("2"), _ => Task.FromResult(new Envelope(new CachedCustomer("Ada", "ada@example.com"))), ct);
                return 0;
            case "pair":
                return await cache.GetOrCreateAsync(new PairOf(("ada", "acme")), async _ => (await prices.PriceAsync(context.Scope.Key, "pair")).Value, ct);
            case "map-ab":
                return await cache.GetOrCreateAsync(new FilteredOf(new() { ["a"] = 1, ["b"] = 2 }), async _ => (await prices.PriceAsync(context.Scope.Key, "map")).Value, ct);
            case "map-ba":
                return await cache.GetOrCreateAsync(new FilteredOf(new() { ["b"] = 2, ["a"] = 1 }), async _ => (await prices.PriceAsync(context.Scope.Key, "map")).Value, ct);
            default:
                var list = await cache.GetOrCreateAsync(new PricesOf("many"), async _ =>
                {
                    await prices.PriceAsync(context.Scope.Key, "many");
                    return Enumerable.Range(0, operation.Size).ToList();
                }, ct);
                // What the caller does to what it was answered is its own.
                list.Add(-1);
                return list.Count;
        }
    }
}

internal sealed class CacheRateHandler(ICache cache, PriceList prices) : IOperationHandler<CacheRate, int>
{
    public async Task<Result<int>> HandleAsync(CacheRate operation, OperationContext context, CancellationToken ct) =>
        await cache.GetOrCreateAsync(new RateOf(operation.Currency), async _ => (await prices.PriceAsync(null, operation.Currency)).Value, ct);
}

internal sealed class CacheModeRepriceHandler(ICache cache) : IOperationHandler<CacheModeReprice, int>
{
    public Task<Result<int>> HandleAsync(CacheModeReprice operation, OperationContext context, CancellationToken ct)
    {
        cache.Invalidate(new ModePriceOf(operation.Sku));
        return Task.FromResult<Result<int>>(0);
    }
}

internal sealed class CacheModeReadHandler(ICache cache, PriceList prices) : IOperationHandler<CacheModeRead, int>
{
    public Task<Result<int>> HandleAsync(CacheModeRead operation, OperationContext context, CancellationToken ct) =>
        operation.ByPartition
            ? cache.GetOrCreateAsync(new ModePriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct)
            : cache.GetOrCreateAsync(new PriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct);
}

internal sealed class CacheRepriceHandler(ICache cache, PriceList prices) : IOperationHandler<CacheReprice, int>
{
    public async Task<Result<int>> HandleAsync(CacheReprice operation, OperationContext context, CancellationToken ct)
    {
        prices.Price = operation.Price;
        if (operation.All)
        {
            cache.InvalidateAll<PriceOf>();
        }
        else
        {
            cache.Invalidate(new PriceOf(operation.Sku));
        }
        if (operation.Fail)
        {
            return Error.Conflict("price.refused", "Refused after invalidating.");
        }
        return operation.ReadAfter ? await cache.GetOrCreateAsync(new PriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct) : 0;
    }
}

internal sealed class CacheRepriceInHandler(ICache cache, PriceList prices) : IOperationHandler<CacheRepriceIn, Unit>
{
    public Task<Result<Unit>> HandleAsync(CacheRepriceIn operation, OperationContext context, CancellationToken ct)
    {
        prices.Price = operation.Price;
        cache.Invalidate(new PriceOf(operation.Sku), inScope: operation.Tenant);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class CachePriceInWriteHandler(ICache cache, PriceList prices) : IOperationHandler<CachePriceInWrite, int>
{
    public Task<Result<int>> HandleAsync(CachePriceInWrite operation, OperationContext context, CancellationToken ct) =>
        cache.GetOrCreateAsync(new PriceOf(operation.Sku), _ => prices.PriceAsync(context.Scope.Key, operation.Sku), ct);
}

internal sealed class CacheMisuseHandler(ICache cache) : IOperationHandler<CacheMisuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CacheMisuse operation, OperationContext context, CancellationToken ct)
    {
        switch (operation.Case)
        {
            case "elsewhere":
                cache.Invalidate(new PriceOf("a"), inScope: "globex");
                break;
            case "shared-in-scope":
                cache.Invalidate(new RateOf("eur"), inScope: "globex");
                break;
            case "personal":
                await cache.GetOrCreateAsync(new CustomerOf("1"), _ => Task.FromResult(new CachedCustomer("Ada", "ada@example.com")), ct);
                break;
            case "secret":
                await cache.GetOrCreateAsync(new CredentialOf("1"), _ => Task.FromResult(new IssuedCredential("ci", "t0k3n")), ct);
                break;
            case "shared-by-partition":
                await cache.GetOrCreateAsync(new SharedByPartitionOf("1"), _ => Task.FromResult(1), ct);
                break;
            case "expiring":
                await cache.GetOrCreateAsync(new ExpiringCustomerOf("1"), _ => Task.FromResult(new CachedCustomer("Ada", "ada@example.com")), ct);
                break;
        }
        return Unit.Value;
    }
}

/// <summary>
/// ICache over HybridCache, through the dispatcher and its fake unit of work: an entry is its operation's scope's, a write's
/// invalidation lands once it commits and never if it rolls back, and what's cached follows the contract's marks.
/// </summary>
public sealed class CacheTests
{
    private static readonly Member Ada = new("ada", "acme");
    private static readonly Member Hank = new("hank", "globex");
    private static readonly Member Root = new("root", null, Admin: true);

    private readonly Store _store = new();
    private readonly PriceList _prices = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, new Outcomes(), more: s =>
        {
            s.AddSingleton(_prices);
            more?.Invoke(s);
        }).GetRequiredService<Dispatcher>();

    /// <summary>A process of its own, its memory its own, sharing the database and the distributed store.</summary>
    private Dispatcher Node(IDistributedCache shared) => Build(s => s.AddSingleton(shared));

    [Fact]
    public async Task A_read_is_kept_in_its_scope_and_another_tenant_reading_the_same_key_reads_its_own()
    {
        var dispatcher = Build();

        Assert.Equal(100, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
        _prices.Price = 200;
        Assert.Equal(100, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
        Assert.Equal(200, (await dispatcher.SendAsync(new CachePrice("globex", "a"), Hank, Ct)).Value);

        Assert.Equal([("acme", "a"), ("globex", "a")], _prices.Asked);
    }

    [Fact]
    public async Task A_platform_read_is_the_platforms_own_entry_and_a_tenants_write_drops_it()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        _prices.Price = 150;

        Assert.Equal(150, (await dispatcher.SendAsync(new CachePlatformPrice("a"), Root, Ct)).Value);
        _prices.Price = 175;
        Assert.Equal(150, (await dispatcher.SendAsync(new CachePlatformPrice("a"), Root, Ct)).Value);

        // A platform entry read every scope's rows, so a scope's write that changes one moves it on too.
        await dispatcher.SendAsync(new CacheReprice("acme", "a", 300), Ada, Ct);
        Assert.Equal(300, (await dispatcher.SendAsync(new CachePlatformPrice("a"), Root, Ct)).Value);
    }

    [Fact]
    public async Task A_shared_key_is_one_entry_for_every_scope()
    {
        var dispatcher = Build();

        await dispatcher.SendAsync(new CacheRate("acme", "eur"), Ada, Ct);
        await dispatcher.SendAsync(new CacheRate("globex", "eur"), Hank, Ct);

        Assert.Single(_prices.Asked);
    }

    [Fact]
    public async Task A_key_by_partition_is_one_entry_for_a_partitions_modes_and_a_plain_key_one_per_mode()
    {
        var dispatcher = Build();
        var live = new Member("ada", "acme:live");
        var test = new Member("ada", "acme:test");

        await dispatcher.SendAsync(new CacheModeRead("acme:live", "a", ByPartition: true), live, Ct);
        await dispatcher.SendAsync(new CacheModeRead("acme:test", "a", ByPartition: true), test, Ct);
        await dispatcher.SendAsync(new CacheModeRead("globex:live", "a", ByPartition: true), new Member("hank", "globex:live"), Ct);
        await dispatcher.SendAsync(new CacheModeRead("acme:live", "b", ByPartition: false), live, Ct);
        await dispatcher.SendAsync(new CacheModeRead("acme:test", "b", ByPartition: false), test, Ct);

        Assert.Equal([("acme:live", "a"), ("globex:live", "a"), ("acme:live", "b"), ("acme:test", "b")], _prices.Asked);
    }

    [Fact]
    public async Task A_write_in_one_mode_drops_what_every_mode_of_its_partition_reads_by_partition()
    {
        var dispatcher = Build();
        var live = new Member("ada", "acme:live");
        await dispatcher.SendAsync(new CacheModeRead("acme:live", "a", ByPartition: true), live, Ct);

        _prices.Price = 300;
        await dispatcher.SendAsync(new CacheModeReprice("acme:test", "a"), new Member("ada", "acme:test"), Ct);

        Assert.Equal(300, (await dispatcher.SendAsync(new CacheModeRead("acme:live", "a", ByPartition: true), live, Ct)).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_that_began_before_a_committed_invalidation_keeps_nothing_a_later_read_answers(bool all)
    {
        var dispatcher = Build();
        var held = _prices.Hold();
        var first = dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        await _prices.Read.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await dispatcher.SendAsync(new CacheReprice("acme", "a", 300, All: all), Ada, Ct);
        // Begun once the writer was answered, while the first read is still running: it never waits on that read's factory.
        var during = await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        held.TrySetResult();

        Assert.Equal(100, (await first).Value);
        Assert.Equal(300, during.Value);
        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task A_read_whose_COMMIT_is_refused_keeps_nothing()
    {
        var dispatcher = Build();
        _store.RefuseCommits = true;
        var refused = await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        _store.RefuseCommits = false;
        _prices.Price = 200;

        Assert.Equal(LeveeErrors.UndeclaredWrite, refused.Error!.Code);
        Assert.Equal(200, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task A_factory_runs_in_its_own_operation_whatever_its_token()
    {
        using var cancellable = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The inner read refuses anywhere but a handler: run elsewhere, the outer factory's read of it fails.
        var nested = await Build().SendAsync(new CacheNested("acme"), Ada, cancellable.Token);

        Assert.Equal(100, nested.Value);
    }

    [Fact]
    public async Task An_entry_is_its_databases_and_the_same_scope_on_another_is_its_own()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        await dispatcher.SendAsync(new CachePlatformPrice("a"), Root, Ct);

        _store.Target = "replica";
        _prices.Price = 200;

        Assert.Equal(200, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
        Assert.Equal(200, (await dispatcher.SendAsync(new CachePlatformPrice("a"), Root, Ct)).Value);
    }

    [Theory]
    [InlineData("secret-inside", "EnvelopeOf caches Envelope, whose token is a [Secret]")]
    [InlineData("personal-inside", "EnvelopeOf cached a Envelope that holds [Personal] data as it's written")]
    [InlineData("pair", "PairOf is a cache key, whose members are written as the contract wire writes them")]
    public async Task What_a_key_or_its_value_holds_as_its_written_is_held_to_the_contract(string shape, string saying)
    {
        var cache = DispatcherTests.Services(_store, new Outcomes(), more: s => s.AddSingleton(_prices)).GetRequiredService<ICache>();
        var context = new OperationContext(Ada, LeveeComposition.Catalog.Find(typeof(CacheShapes))!, new WorkScope("acme", ReadOnly: true), DateTimeOffset.UtcNow);

        Exception? refused;
        using (AmbientOperation.Enter(context))
        {
            refused = await Record.ExceptionAsync(() => new CacheShapesHandler(cache, _prices).HandleAsync(new CacheShapes("acme", shape), context, Ct));
        }

        Assert.Contains(saying, Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_maps_entries_in_another_order_are_one_key()
    {
        var dispatcher = Build();

        await dispatcher.SendAsync(new CacheShapes("acme", "map-ab"), Ada, Ct);
        await dispatcher.SendAsync(new CacheShapes("acme", "map-ba"), Ada, Ct);

        Assert.Single(_prices.Asked);
    }

    [Theory]
    [InlineData(3, 1)]
    // Over HybridCache's payload limit: answered, never kept, so never the same instance twice either.
    [InlineData(100, 2)]
    public async Task Every_read_is_a_copy_of_its_own_and_one_too_large_is_not_kept(int size, int asked)
    {
        var dispatcher = Build(s => s.Configure<Microsoft.Extensions.Caching.Hybrid.HybridCacheOptions>(o => o.MaximumPayloadBytes = 64));

        var first = await dispatcher.SendAsync(new CacheShapes("acme", "many", size), Ada, Ct);
        var second = await dispatcher.SendAsync(new CacheShapes("acme", "many", size), Ada, Ct);

        Assert.Equal((size + 1, size + 1), (first.Value, second.Value));
        Assert.Equal(asked, _prices.Asked.Count);
    }

    [Fact]
    public async Task Another_processes_invalidation_is_read_once_this_ones_local_expiry_passes()
    {
        var shared = new HeldStore();
        var a = Node(shared);
        var b = Node(shared);
        await b.SendAsync(new CacheQuickPrice("acme", "q"), Ada, Ct);
        // Past b's local expiry, read again from the distributed store: what b knows of the key, its generations included.
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
        Assert.Equal(100, (await b.SendAsync(new CacheQuickPrice("acme", "q"), Ada, Ct)).Value);

        await a.SendAsync(new CacheQuickReprice("acme", 300), Ada, Ct);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);

        Assert.Equal(300, (await b.SendAsync(new CacheQuickPrice("acme", "q"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task A_publication_the_distributed_store_takes_late_lands_where_no_reader_looks_once_invalidated()
    {
        var shared = new HeldStore();
        var a = Node(shared);
        var b = Node(shared);
        var release = shared.HoldEntries();
        var reading = a.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        await shared.Holding.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await b.SendAsync(new CacheReprice("acme", "a", 300), Ada, Ct);
        release.TrySetResult();
        await reading;

        Assert.Equal(300, (await b.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task A_failure_is_answered_and_not_kept()
    {
        var dispatcher = Build();

        var first = await dispatcher.SendAsync(new CachePrice("acme", "missing"), Ada, Ct);
        var second = await dispatcher.SendAsync(new CachePrice("acme", "missing"), Ada, Ct);

        Assert.Equal(("price.missing", "price.missing"), (first.Error!.Code, second.Error!.Code));
        Assert.Equal(2, _prices.Asked.Count);
    }

    [Fact]
    public async Task A_writes_invalidation_lands_once_it_commits()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);

        await dispatcher.SendAsync(new CacheReprice("acme", "a", 300), Ada, Ct);

        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task A_write_that_rolls_back_invalidates_nothing()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);

        var refused = await dispatcher.SendAsync(new CacheReprice("acme", "a", 300, Fail: true), Ada, Ct);

        Assert.Equal("price.refused", refused.Error!.Code);
        Assert.Equal(100, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
        Assert.Single(_prices.Asked);
    }

    [Fact]
    public async Task A_commit_whose_answer_was_lost_invalidates_as_if_it_committed()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);

        _store.LoseCommits = true;
        await dispatcher.SendAsync(new CacheReprice("acme", "a", 300), Ada, Ct);
        _store.LoseCommits = false;

        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task Invalidating_a_key_type_drops_its_every_entry_in_the_scope_and_none_in_another()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        await dispatcher.SendAsync(new CachePrice("acme", "b"), Ada, Ct);
        await dispatcher.SendAsync(new CachePrice("globex", "a"), Hank, Ct);

        await dispatcher.SendAsync(new CacheReprice("acme", "a", 300, All: true), Ada, Ct);

        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "b"), Ada, Ct)).Value);
        Assert.Equal(100, (await dispatcher.SendAsync(new CachePrice("globex", "a"), Hank, Ct)).Value);
    }

    [Fact]
    public async Task A_key_the_write_invalidated_reads_through_to_its_factory_for_the_rest_of_it()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);

        var read = await dispatcher.SendAsync(new CacheReprice("acme", "a", 300, ReadAfter: true), Ada, Ct);

        Assert.Equal(300, read.Value);
    }

    [Fact]
    public async Task A_write_reads_what_is_kept_but_keeps_nothing_it_read()
    {
        var dispatcher = Build();

        await dispatcher.SendAsync(new CachePriceInWrite("acme", "a"), Ada, Ct);
        await dispatcher.SendAsync(new CachePriceInWrite("acme", "a"), Ada, Ct);
        Assert.Equal(2, _prices.Asked.Count);

        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);
        _prices.Price = 200;
        Assert.Equal(100, (await dispatcher.SendAsync(new CachePriceInWrite("acme", "a"), Ada, Ct)).Value);
        Assert.Equal(3, _prices.Asked.Count);
    }

    [Fact]
    public async Task A_platform_operation_invalidates_the_scope_it_names()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct);

        await dispatcher.SendAsync(new CacheRepriceIn("acme", "a", 300), Root, Ct);

        Assert.Equal(300, (await dispatcher.SendAsync(new CachePrice("acme", "a"), Ada, Ct)).Value);
    }

    [Fact]
    public async Task What_the_cache_refuses_in_a_handler_is_a_bug_answered_internal()
    {
        var refused = await Build().SendAsync(new CacheMisuse("acme", "elsewhere"), Ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error!.Code);
    }

    [Theory]
    [InlineData("elsewhere", "only a platform operation reaches another scope's entries")]
    [InlineData("shared-in-scope", "but RateOf is Shared, one entry for every scope")]
    [InlineData("personal", "CustomerOf caches CachedCustomer, whose email is [Personal], with no expiry of its own")]
    [InlineData("secret", "CredentialOf caches IssuedCredential, whose token is a [Secret]")]
    [InlineData("shared-by-partition", "SharedByPartitionOf's [CacheKey] is both Shared, one entry for every scope, and ByPartition")]
    [InlineData("expiring", null)]
    public async Task What_the_cache_refuses_is_thrown_with_its_fix(string misuse, string? saying)
    {
        var cache = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<ICache>();
        var context = new OperationContext(Ada, LeveeComposition.Catalog.Find(typeof(CacheMisuse))!, new WorkScope("acme", ReadOnly: false), DateTimeOffset.UtcNow);

        Exception? refused;
        using (AmbientOperation.Enter(context))
        {
            refused = await Record.ExceptionAsync(() => new CacheMisuseHandler(cache).HandleAsync(new CacheMisuse("acme", misuse), context, Ct));
        }

        if (saying is null)
        {
            Assert.Null(refused);
            return;
        }
        Assert.Contains(saying, Assert.IsType<InvalidOperationException>(refused).Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_a_handler_the_cache_is_refused()
    {
        var cache = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<ICache>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrCreateAsync(new PriceOf("a"), _ => Task.FromResult(1), Ct));

        Assert.Contains("was read from the cache outside any operation", refused.Message, StringComparison.Ordinal);
        Assert.Contains("invalidated in the cache outside any operation",
            Assert.Throws<InvalidOperationException>(() => cache.Invalidate(new PriceOf("a"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_read_is_counted_on_Levees_meter_by_its_key_type_and_what_answered_it()
    {
        var counted = new ConcurrentQueue<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == LeveeTelemetry.MeterName && instrument.Name == "levee.cache.lookups")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var found = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            if (found["levee.cache.key"] as string == typeof(RateOf).FullName)
            {
                counted.Enqueue((string)found["levee.cache.result"]!);
            }
        });
        listener.Start();
        var dispatcher = Build();

        await dispatcher.SendAsync(new CacheRate("acme", "usd"), Ada, Ct);
        await dispatcher.SendAsync(new CacheRate("acme", "usd"), Ada, Ct);

        Assert.Equal(["miss", "hit"], counted);
    }
}

/// <summary>A distributed store whose writes of entries can be held, as a slow or partitioned store delays them; generations go through.</summary>
internal sealed class HeldStore : IDistributedCache
{
    private readonly MemoryDistributedCache _store = new(Options.Create(new MemoryDistributedCacheOptions()));
    private TaskCompletionSource? _release;

    public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource HoldEntries() => _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public byte[]? Get(string key) => _store.Get(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _store.GetAsync(key, token);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _store.Set(key, value, options);

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        if (_release is { } release && !key.StartsWith("levee:gen:", StringComparison.Ordinal))
        {
            Holding.TrySetResult();
            await release.Task;
        }
        await _store.SetAsync(key, value, options, token);
    }

    public void Refresh(string key) => _store.Refresh(key);

    public Task RefreshAsync(string key, CancellationToken token = default) => _store.RefreshAsync(key, token);

    public void Remove(string key) => _store.Remove(key);

    public Task RemoveAsync(string key, CancellationToken token = default) => _store.RemoveAsync(key, token);
}
