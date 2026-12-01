using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// Vendors' OAuth grants kept in memory, for a test of an adapter alone: leased, re-read and fenced as a durable store is,
/// and not durable, so a Host that refreshes connections' grants doesn't start on it. The key ring they're encrypted with is
/// kept beside them, so two compositions handed one store read each other's grants, as two nodes do.
/// </summary>
public sealed class ProviderGrantsInMemory : IProviderGrantStore, IProviderGrantRing
{
    private readonly Lock _lock = new();
    private readonly Dictionary<ProviderGrantKey, Kept> _grants = [];
    private readonly List<string> _ring = [];
    private bool _ringHeld;
    private long _fences;

    internal ProviderGrantsInMemory()
    {
    }

    public bool Durable => false;

    public Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_lock)
        {
            return Task.FromResult(_grants.TryGetValue(key, out var kept) ? Copy(kept.Grant) : null);
        }
    }

    public async Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        while (true)
        {
            lock (_lock)
            {
                var kept = _grants.TryGetValue(key, out var found) ? found : new Kept(null, 0, 0, DateTimeOffset.MinValue);
                if (kept.HeldUntil <= DateTimeOffset.UtcNow)
                {
                    var fence = ++_fences;
                    _grants[key] = kept with { Fence = fence, HeldUntil = DateTimeOffset.UtcNow + hold };
                    return new Lease(this, key, fence, Copy(kept.Grant));
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(5), ct);
        }
    }

    IReadOnlyList<string> IProviderGrantRing.Elements()
    {
        lock (_lock)
        {
            return [.. _ring];
        }
    }

    void IProviderGrantRing.Add(string name, string element)
    {
        lock (_lock)
        {
            _ring.Add(element);
        }
    }

    string IProviderGrantRing.Where() => "the in-memory store";

    async Task<IAsyncDisposable> IProviderGrantRing.HoldAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_lock)
            {
                if (!_ringHeld)
                {
                    _ringHeld = true;
                    return new RingHeld(this);
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(5), ct);
        }
    }

    private sealed class RingHeld(ProviderGrantsInMemory store) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            lock (store._lock)
            {
                store._ringHeld = false;
            }
            return ValueTask.CompletedTask;
        }
    }

    private bool Write(ProviderGrantKey key, long fence, byte[]? grant)
    {
        lock (_lock)
        {
            if (!_grants.TryGetValue(key, out var kept) || kept.Fence != fence || kept.HeldUntil <= DateTimeOffset.UtcNow)
            {
                return false;
            }
            _grants[key] = new Kept(Copy(grant), kept.Version + 1, 0, DateTimeOffset.MinValue);
            return true;
        }
    }

    private void Release(ProviderGrantKey key, long fence)
    {
        lock (_lock)
        {
            if (_grants.TryGetValue(key, out var kept) && kept.Fence == fence)
            {
                _grants[key] = kept with { Fence = 0, HeldUntil = DateTimeOffset.MinValue };
            }
        }
    }

    /// <summary>What's kept is its own bytes, never a caller's: a grant changes only through a lease.</summary>
    private static byte[]? Copy(byte[]? grant) => grant?.ToArray();

    private sealed record Kept(byte[]? Grant, long Version, long Fence, DateTimeOffset HeldUntil);

    private sealed class Lease(ProviderGrantsInMemory store, ProviderGrantKey key, long fence, byte[]? grant) : IProviderGrantLease
    {
        private bool _written;

        public byte[]? Grant => grant;

        public Task<bool> WriteAsync(byte[]? written, CancellationToken ct)
        {
            if (_written)
            {
                throw new InvalidOperationException($"{key}'s lease was written already: a lease writes once.");
            }
            _written = true;
            return Task.FromResult(store.Write(key, fence, written));
        }

        public ValueTask DisposeAsync()
        {
            store.Release(key, fence);
            return ValueTask.CompletedTask;
        }
    }
}

public static class ProviderGrantsInMemoryServiceCollectionExtensions
{
    /// <summary>
    /// Keeps vendors' OAuth grants of what <paramref name="services"/> composes in memory, in place of the database's, and
    /// returns the store: for a test of an adapter alone, which hands its grant in through <c>ProviderGrants&lt;TClient&gt;</c>
    /// as the app does.
    /// </summary>
    public static ProviderGrantsInMemory AddLeveeProviderGrantsInMemory(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var store = new ProviderGrantsInMemory();
        services.Replace(ServiceDescriptor.Singleton<IProviderGrantStore>(store));
        return store;
    }
}

/// <summary>
/// What every <see cref="IProviderGrantStore"/> holds, checked against a store as Levee.Http uses it: run it in the tests of
/// a store of the app's. It throws, naming the guarantee, at the first one the store breaks.
/// </summary>
public static class ProviderGrantStoreConformance
{
    /// <summary>
    /// Checks <paramref name="store"/> as one node uses it; <see cref="CheckAsync(IProviderGrantStore, IProviderGrantStore, CancellationToken)"/>
    /// checks it as two do, which is what a store shared between nodes is for.
    /// </summary>
    public static Task CheckAsync(IProviderGrantStore store, CancellationToken ct) => CheckAsync(store, store, ct);

    /// <summary>
    /// Checks <paramref name="store"/> and <paramref name="another"/>, a second instance over the same storage, constructed as
    /// another node constructs its own: two keys never see each other's grant; a lease re-reads what the one before it wrote,
    /// on either; a write forgets as well as keeps; however many refresh a stale grant at once, on both, one exchange is made
    /// and every one of them answers its grant; and a lease that ran out writes nothing over the newer grant of the lease had
    /// after it on the other. Each run uses keys of its own, so it's run against a store that's in use.
    /// </summary>
    public static async Task CheckAsync(IProviderGrantStore store, IProviderGrantStore another, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(another);
        var run = Guid.NewGuid().ToString("N");
        var hold = TimeSpan.FromSeconds(30);

        var tenant = new ProviderGrantKey("conformance", $"connection-{run}", $"tenant-{run}");
        var other = new ProviderGrantKey("conformance", $"connection-{run}", $"another-{run}");
        var provider = new ProviderGrantKey("conformance-other", $"connection-{run}", $"tenant-{run}");
        var connection = new ProviderGrantKey("conformance", $"other-{run}", $"tenant-{run}");
        foreach (var key in new[] { tenant, other, provider, connection })
        {
            await using var lease = await store.LeaseAsync(key, hold, ct);
            Hold(await lease.WriteAsync(Text(key.ToString()), ct), "a lease had and written at once writes", key);
        }
        foreach (var key in new[] { tenant, other, provider, connection })
        {
            Hold(Read(await another.ReadAsync(key, ct)) == key.ToString(), "two keys never see each other's grant, and another node reads what one kept", key);
        }

        await using (var lease = await store.LeaseAsync(tenant, hold, ct))
        {
            Hold(Read(lease.Grant) == tenant.ToString(), "a lease reads the grant as it's had", tenant);
            Hold(await lease.WriteAsync(null, ct), "a lease writes", tenant);
        }
        Hold(await store.ReadAsync(tenant, ct) is null, "a write of none forgets the grant", tenant);
        await using (var lease = await another.LeaseAsync(tenant, hold, ct))
        {
            Hold(lease.Grant is null, "a lease reads a forgotten grant as none", tenant);
        }

        await OneExchangeAsync([store, another], connection, hold, ct);
        await FencedAsync(store, another, other, ct);
    }

    /// <summary>Eight refreshes of one stale grant at once, as eight nodes would, across both instances: the store's lease lets one exchange.</summary>
    private static async Task OneExchangeAsync(IProviderGrantStore[] nodes, ProviderGrantKey key, TimeSpan hold, CancellationToken ct)
    {
        var exchanges = 0;
        var refreshes = await Task.WhenAll(Enumerable.Range(0, 8).Select(n => Task.Run(() => ProviderGrantLeases.FreshAsync<string>(nodes[n % nodes.Length], key, hold,
            kept => Read(kept) is { } grant && grant.StartsWith("fresh:", StringComparison.Ordinal) ? grant : null,
            async kept =>
            {
                var exchange = Interlocked.Increment(ref exchanges);
                // Long enough that every other refresh is waiting on the lease by now.
                await Task.Delay(TimeSpan.FromMilliseconds(200), CancellationToken.None);
                var refreshed = $"fresh:{exchange}";
                return (refreshed, Text(refreshed), true);
            }, ct), ct)));
        Hold(exchanges == 1, $"refreshes of one grant at once make one exchange, not {exchanges}", key);
        Hold(refreshes.All(r => r.IsSuccess && r.Value == "fresh:1"), "every refresh waiting on the lease answers the grant the one before it wrote", key);
        Hold(Read(await nodes[^1].ReadAsync(key, ct)) == "fresh:1", "a refresh's grant is kept", key);
    }

    /// <summary>A lease held past its hold, by a node that stopped: the other node has it next, and the first one's late write is refused.</summary>
    private static async Task FencedAsync(IProviderGrantStore store, IProviderGrantStore another, ProviderGrantKey key, CancellationToken ct)
    {
        var stalled = await store.LeaseAsync(key, TimeSpan.FromMilliseconds(500), ct);
        try
        {
            using var waited = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waited.CancelAfter(TimeSpan.FromSeconds(20));
            await using (var next = await another.LeaseAsync(key, TimeSpan.FromSeconds(30), waited.Token))
            {
                Hold(await next.WriteAsync(Text("newer"), ct), "the lease had once the one before ran out writes", key);
            }
            Hold(!await stalled.WriteAsync(Text("stale"), ct), "a lease that ran out writes nothing", key);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"The store held a lease past its hold: {key}'s lease of 500 ms kept the next one waiting 20 seconds.");
        }
        finally
        {
            await stalled.DisposeAsync();
        }
        Hold(Read(await store.ReadAsync(key, ct)) == "newer", "a lease that ran out leaves the newer grant as it was", key);
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static string? Read(byte[]? grant) => grant is null ? null : Encoding.UTF8.GetString(grant);

    private static void Hold(bool holds, string guarantee, ProviderGrantKey key)
    {
        if (!holds)
        {
            throw new InvalidOperationException($"The store doesn't hold that {guarantee} ({key}).");
        }
    }
}
