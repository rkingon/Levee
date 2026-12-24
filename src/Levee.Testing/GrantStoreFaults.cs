using Microsoft.Extensions.DependencyInjection;

namespace Levee.Testing;

/// <summary>Where a send asks the grant store, to fail it there: whether its token may be sent, or the token's handoff to the wire.</summary>
public enum GrantStoreStep
{
    /// <summary>Whether a grant's token may be sent now (or what a consent waiting holds, or which consent stands).</summary>
    Decision,

    /// <summary>A token handed to the wire, checked against the consent it was sent under (a refresh's too).</summary>
    Handoff,
}

/// <summary>
/// The grant store failing on demand, as a store that doesn't answer does, for the sends of one scope: what a test of a tool's
/// unavailable path sets, in a Host every test shares, each on a tenant of its own. A send failed here answers what production's
/// would (<c>store.unavailable</c>, the store's and never the vendor's, its handler's own mapping after it), and nothing reaches
/// the vendor's wire.
/// </summary>
public sealed class GrantStoreFaults
{
    private readonly Faults _faults = new();

    internal GrantStoreFaults()
    {
    }

    internal IGrantStoreFaults Hook => _faults;

    /// <summary>The next call a send in <paramref name="scope"/> (a partition's key; a send in no one's scope isn't one) makes of the store (at <paramref name="step"/>, or any) fails, once.</summary>
    public GrantStoreFault FailNext(string scope, GrantStoreStep? step = null) => _faults.Add(scope, step, once: true);

    /// <summary>Every call a send in <paramref name="scope"/> makes of the store (at <paramref name="step"/>, or any) fails, until the fault is disposed.</summary>
    public GrantStoreFault Fail(string scope, GrantStoreStep? step = null) => _faults.Add(scope, step, once: false);

    private sealed class Faults : IGrantStoreFaults
    {
        private readonly Lock _lock = new();
        private readonly List<GrantStoreFault> _set = [];

        public GrantStoreFault Add(string scope, GrantStoreStep? step, bool once)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(scope);
            var fault = new GrantStoreFault(scope, step, once, Remove);
            lock (_lock)
            {
                _set.Add(fault);
            }
            return fault;
        }

        private void Remove(GrantStoreFault fault)
        {
            lock (_lock)
            {
                _set.Remove(fault);
            }
        }

        public void Before(string scope, GrantStoreCall call)
        {
            var step = call == GrantStoreCall.Decision ? GrantStoreStep.Decision : GrantStoreStep.Handoff;
            GrantStoreFault? failing;
            lock (_lock)
            {
                failing = _set.FirstOrDefault(f => f.Matches(scope, step));
                if (failing is { Once: true })
                {
                    _set.Remove(failing);
                }
            }
            if (failing is not null)
            {
                failing.Count();
                throw new TimeoutException($"The grant store didn't answer: a test failed its {step} in {scope} (GrantStoreFaults).");
            }
        }
    }
}

/// <summary>One fault set on the grant store: how many calls it failed, and, disposed, it fails no more.</summary>
public sealed class GrantStoreFault : IDisposable
{
    private readonly Action<GrantStoreFault> _remove;
    private int _failed;

    internal GrantStoreFault(string scope, GrantStoreStep? step, bool once, Action<GrantStoreFault> remove) =>
        (Scope, Step, Once, _remove) = (scope, step, once, remove);

    internal string Scope { get; }

    internal GrantStoreStep? Step { get; }

    internal bool Once { get; }

    /// <summary>How many calls it failed.</summary>
    public int Failed => Volatile.Read(ref _failed);

    internal bool Matches(string scope, GrantStoreStep step) => Scope == scope && (Step is null || Step == step);

    internal void Count() => Interlocked.Increment(ref _failed);

    public void Dispose() => _remove(this);
}

public static class GrantStoreFaultsServiceCollectionExtensions
{
    /// <summary>
    /// The grant store's faults, set by a test on the sends of its own scope; none is set until a test sets one. The store
    /// itself, and every check of it as the Host starts, is the one the Host composes.
    /// </summary>
    public static GrantStoreFaults AddLeveeGrantStoreFaults(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(d => d.ServiceType == typeof(GrantStoreFaults))?.ImplementationInstance is GrantStoreFaults added)
        {
            return added;
        }
        var faults = new GrantStoreFaults();
        services.AddSingleton(faults);
        services.AddSingleton(faults.Hook);
        return faults;
    }
}
