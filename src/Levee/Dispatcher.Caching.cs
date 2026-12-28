using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>A <see cref="CachedAttribute"/> read's store and key in this transaction, or null where its result isn't kept here.</summary>
    private async Task<Keeping?> KeepingAsync(OperationDescriptor descriptor, IOperation operation, OperationContext context, IUnitOfWork unit,
        IServiceProvider services, CancellationToken ct)
    {
        var (scope, principal) = (context.Scope, context.Principal);
        // A secret only its value's own type declares (behind an interface) is past what start refused (LEVEE121): its key would
        // hold the secret's digest. Under a fill kept across scopes, a read kept for one scope's caller would be answered to all.
        // A consenting read is the person's, though the database shows it the holder's rows: kept under the holder, it'd be the holder's answer.
        if (descriptor.Cached is not { } cached || !scope.ReadOnly || scope.Platform || scope.Consenting || context.SentBy?.AcrossScopesFill is not null
            || services.GetService<IReadCache>() is not { } store
            || LeveeJson.FindSecretIn(operation, descriptor.InputType, LeveeJson.Options) is not null
            || await unit.ReadGenerationAsync(ct) is not { } generation)
        {
            return null;
        }
        if (ReadCacheKeys.Of(descriptor, cached, operation, scope, principal, generation, () => descriptor.HandlerType(services), options.AppVersion) is not { } key)
        {
            LogCallerUnkeyed(log, descriptor.Name, principal.GetType().Name);
            return null;
        }
        return new Keeping(store, cached, key, generation.Target);
    }

    /// <summary>
    /// A kept result, as its caller is answered: the wire it was kept as, or read back typed. One its contract can't read (a
    /// store holding another build's under a key that collided) is a miss, logged. Each billed send its fill made is told
    /// saved, under <paramref name="caller"/>: what the call didn't pay for, never written anywhere.
    /// </summary>
    private Result<object?>? Answer(OperationDescriptor descriptor, string hit, bool asWire, Observation observed, ProviderCaller caller)
    {
        object? typed;
        JsonElement kept;
        IReadOnlyList<SavedSend> saved;
        try
        {
            (kept, saved) = KeptRead.Read(hit);
            typed = Read(descriptor, kept);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A source's filter's read: what didn't read may be of the delivery, so only its type is said.
            if (AmbientOperation.Filtering is not null)
            {
                LogKeptUnreadableFiltering(log, descriptor.Name, e.GetType().Name);
            }
            else
            {
                LogKeptUnreadable(log, e, descriptor.Name);
            }
            observed.ReadCache(hit: false);
            return null;
        }
        observed.ReadCache(hit: true);
        if (observed.Drained || KeepsResults)
        {
            observed.Result = SafeRedactResult(descriptor, typed);
        }
        if (Events is { } events && saved.Count > 0)
        {
            try
            {
                foreach (var send in saved)
                {
                    events.Publish(ObservedFacts.Provider(caller, new ProductEventProvider(send.Provider, send.Action, "saved") { SavedFrom = send.Id.ToString() },
                        time.GetUtcNow(), status: null, error: null, durationMs: null, observed.TraceId, events.AppVersion));
                }
            }
            catch (Exception e)
            {
                Telemetry.ObservedFailed(log, e, descriptor.Name);
            }
        }
        return Result<object?>.Success(asWire ? kept : typed);
    }

    /// <summary>Keeps a read's result once its transaction ended: a store that refuses it is logged, and the read stands.</summary>
    private async Task KeepAsync(OperationDescriptor descriptor, Keeping keeping, string kept)
    {
        try
        {
            await keeping.Store.SetAsync(keeping.Key, kept, TimeSpan.FromSeconds(keeping.Cached.Seconds), ReadCacheKeys.HoldsPersonal(descriptor.ResultType),
                CancellationToken.None);
        }
        catch (Exception e)
        {
            LogKeepFailed(log, e, descriptor.Name);
            Telemetry.CacheWrite(descriptor.Name, stored: false, log);
            return;
        }
        Telemetry.CacheWrite(descriptor.Name, stored: true, log);
    }

    // The kept reads being filled in this process, by key: a miss of one waits for it rather than running the read again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Fill> _fills = new(StringComparer.Ordinal);

    /// <summary>How many callers wait on a fill in this process now.</summary>
    internal int Waiting => _fills.Values.Sum(f => f.Waiting);

    /// <summary>
    /// One run of a kept read's handler, which every concurrent miss of its key in this process waits for: what it kept, once its
    /// transaction committed, or null where it kept nothing, so each waiter runs the read itself. Found under its key until the
    /// store holds what it kept (or it's closed sooner, a hit's that may be about to expire): a miss after that asks the store.
    /// </summary>
    private sealed class Fill(string key, System.Collections.Concurrent.ConcurrentDictionary<string, Fill> fills)
    {
        private readonly TaskCompletionSource<string?> _kept = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _led;
        private int _waiting;

        public int Waiting => Volatile.Read(ref _waiting);

        /// <summary>Whether this caller is the one that runs it: the first to ask.</summary>
        public bool Lead() => Interlocked.Exchange(ref _led, 1) == 0;

        /// <summary>What its waiters are answered: a result its leader's transaction committed.</summary>
        public void Keep(string kept) => _kept.TrySetResult(kept);

        /// <summary>No longer found by a later miss, whoever already waits on it.</summary>
        public void Close() => fills.TryRemove(KeyValuePair.Create(key, this));

        /// <summary>Ended however its leader's call ended: nothing for its waiters, unless it kept something already.</summary>
        public void End()
        {
            _kept.TrySetResult(null);
            Close();
        }

        /// <summary>What it kept; its caller's cancellation ends the wait alone, never the fill.</summary>
        public async Task<string?> WaitAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _waiting);
            try
            {
                return await _kept.Task.WaitAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }
        }
    }

    // Set in a fill's leader's flow, from its handler on: whatever runs under it, a check's send or work detached from one, never waits.
    private static readonly AsyncLocal<bool> Filling = new();

    /// <summary>
    /// One call's turns at a kept read: whether its quota is counted yet, and in which database; whether it may wait on another's
    /// fill; and the fill it leads or waits on.
    /// </summary>
    private sealed class Turn
    {
        public bool Charged { get; set; }

        public string? CountedAt { get; set; }

        public bool MayWait { get; init; }

        public Fill? Leads { get; set; }

        public Fill? Waits { get; set; }

        /// <summary>The call a person must approve, refused for want of it: recorded for them once its unit has rolled back.</summary>
        public ApprovalAsked? Unapproved { get; set; }
    }

    private sealed record Keeping(IReadCache Store, CachedAttribute Cached, string Key, string Target);

    private static JsonElement Parse(string wire)
    {
        using var document = JsonDocument.Parse(wire);
        return document.RootElement.Clone();
    }

    /// <summary>A result Levee wrote itself, read back: one its own contract can't read is a bug.</summary>
    private static object? Read(OperationDescriptor descriptor, JsonElement wire) =>
        ContractWire.ReadResult(descriptor, wire, problem => throw new InvalidOperationException(problem)).Value;

    /// <summary>A result its contract says may carry a secret, at any depth or in any subtype it declares: never kept, never replayed.</summary>
    private static bool DeclaresSecret(OperationDescriptor descriptor) => LeveeJson.FindSecret(descriptor.ResultType, LeveeJson.Options) is not null;
}
