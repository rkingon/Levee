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
        if (descriptor.Cached is not { } cached || !scope.ReadOnly || scope.Platform || context.SentBy?.AcrossScopesFill is not null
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
        return new Keeping(store, cached, key);
    }

    /// <summary>
    /// The result kept under the read's key, as its caller is answered: the wire it was kept as, or read back typed. One its
    /// contract can't read (a store holding another build's under a key that collided) is a miss, logged. Each billed send
    /// its fill made is told saved, under <paramref name="caller"/>: what the call didn't pay for, never written anywhere.
    /// </summary>
    private async Task<Result<object?>?> AnsweredAsync(OperationDescriptor descriptor, Keeping keeping, bool asWire, Observation observed, ProviderCaller caller,
        CancellationToken ct)
    {
        if (await keeping.Store.GetAsync(keeping.Key, ct) is not { } hit)
        {
            observed.ReadCache(hit: false);
            return null;
        }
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
            LogKeptUnreadable(log, e, descriptor.Name);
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
    private async Task KeepAsync(OperationDescriptor descriptor, Keeping keeping, JsonElement result, IReadOnlyList<SavedSend> saved)
    {
        try
        {
            await keeping.Store.SetAsync(keeping.Key, new KeptRead(result, saved).Write(), TimeSpan.FromSeconds(keeping.Cached.Seconds),
                ReadCacheKeys.HoldsPersonal(descriptor.ResultType), CancellationToken.None);
        }
        catch (Exception e)
        {
            LogKeepFailed(log, e, descriptor.Name);
        }
    }

    private sealed record Keeping(IReadCache Store, CachedAttribute Cached, string Key);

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
