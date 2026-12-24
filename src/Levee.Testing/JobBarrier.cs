using Microsoft.Extensions.DependencyInjection;

namespace Levee.Testing;

/// <summary>
/// Holds a job's run at the point it's about to run (authorized, before its unit of work opens and before it sends anything),
/// for one operation in one scope, until the test releases it: what a test of a state mid-flight (a reply queued, not yet sent)
/// reads deterministically, where a timed wait would guess. Jobs of other operations or scopes run untouched.
/// </summary>
public sealed class JobBarrier
{
    private readonly Gate _gate = new();

    internal JobBarrier()
    {
    }

    internal IJobGate Hook => _gate;

    /// <summary>
    /// The next run of a job of <typeparamref name="TOperation"/> in <paramref name="scope"/>, a partition's key (its operation's or its discard's; one in no one's scope isn't held)
    /// waits at the barrier until <see cref="JobHold.Release"/>, or the hold is disposed. One run: those after it pass.
    /// </summary>
    public JobHold Hold<TOperation>(string scope)
        where TOperation : IOperation
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        return _gate.Add(new JobHold(typeof(TOperation), scope, _gate.Remove));
    }

    private sealed class Gate : IJobGate
    {
        private readonly Lock _lock = new();
        private readonly List<JobHold> _holds = [];

        public JobHold Add(JobHold hold)
        {
            lock (_lock)
            {
                _holds.Add(hold);
            }
            return hold;
        }

        public void Remove(JobHold hold)
        {
            lock (_lock)
            {
                _holds.Remove(hold);
            }
        }

        public async Task BeforeAsync(OperationDescriptor operation, WorkScope scope, CancellationToken ct)
        {
            JobHold? holding;
            lock (_lock)
            {
                holding = _holds.FirstOrDefault(h => h.Operation == operation.InputType && h.Scope == scope.Key);
                if (holding is not null)
                {
                    _holds.Remove(holding);
                }
            }
            if (holding is not null)
            {
                await holding.WaitAsync(ct);
            }
        }
    }
}

/// <summary>A job's run held at the barrier: reached once it waits there, released by the test, and released as it's disposed.</summary>
public sealed class JobHold : IDisposable
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<JobHold> _remove;

    internal JobHold(Type operation, string scope, Action<JobHold> remove) => (Operation, Scope, _remove) = (operation, scope, remove);

    internal Type Operation { get; }

    internal string Scope { get; }

    /// <summary>Done once the job's run waits at the barrier: what the test asserts mid-flight after.</summary>
    public Task ReachedAsync(CancellationToken ct) => _reached.Task.WaitAsync(ct);

    /// <summary>Lets the held run go on.</summary>
    public void Release() => _released.TrySetResult();

    internal async Task WaitAsync(CancellationToken ct)
    {
        _reached.TrySetResult();
        await _released.Task.WaitAsync(ct);
    }

    public void Dispose()
    {
        _remove(this);
        Release();
    }
}

public static class JobBarrierServiceCollectionExtensions
{
    /// <summary>The barrier a test holds a job's run at, in the Host that works the queue; it holds nothing until a test says what.</summary>
    public static JobBarrier AddLeveeJobBarrier(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(d => d.ServiceType == typeof(JobBarrier))?.ImplementationInstance is JobBarrier added)
        {
            return added;
        }
        var barrier = new JobBarrier();
        services.AddSingleton(barrier);
        services.AddSingleton(barrier.Hook);
        return barrier;
    }
}
