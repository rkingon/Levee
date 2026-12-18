using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The identity login's work that holds a connection while it takes another (a web's refresh in its turn, the sweep's run, a
/// consent's turn, a way in removed under its lock), admitted before it takes the first, at most one fewer at once than the
/// pool holds. Each takes one more at a time, whose work needs nothing further, and while it waits for that one holds no lock
/// unadmitted work waits on, so one is always left for it: holders wait here for each other, never all on the pool until its
/// timeout.
/// </summary>
internal sealed class HeldConnections
{
    private readonly SemaphoreSlim? _admitted;

    public HeldConnections([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity)
    {
        var settings = new NpgsqlConnectionStringBuilder(identity.ConnectionString);
        // Unpooled, every connection opened is a new one: nothing to wait on.
        Capacity = settings.Pooling ? Math.Max(1, settings.MaxPoolSize - 1) : null;
        _admitted = Capacity is { } capacity ? new SemaphoreSlim(capacity, capacity) : null;
    }

    public int? Capacity { get; }

    /// <summary>Those waiting to be admitted.</summary>
    internal int Waiting => Volatile.Read(ref _waiting);

    private int _waiting;

    /// <summary>Admitted until the answer is disposed, once.</summary>
    public async Task<IAsyncDisposable> AdmitAsync(CancellationToken ct)
    {
        if (_admitted is null)
        {
            return Admission.None;
        }
        Interlocked.Increment(ref _waiting);
        try
        {
            await _admitted.WaitAsync(ct);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
        return new Admission(_admitted);
    }

    /// <summary>
    /// Admitted within <paramref name="within"/>, or refused <see cref="LeveeErrors.StoreUnavailable"/>: what holds an admission
    /// for a call may wait on the very call that waits here.
    /// </summary>
    public async Task<IAsyncDisposable> AdmitWithinAsync(TimeSpan within, CancellationToken ct)
    {
        if (_admitted is null)
        {
            return Admission.None;
        }
        Interlocked.Increment(ref _waiting);
        try
        {
            return await _admitted.WaitAsync(within, ct) ? new Admission(_admitted)
                : throw new OperationRefusedException(Error.Unavailable(LeveeErrors.StoreUnavailable,
                    "Every identity connection a call may hold was held, by calls in flight, for as long as it waited: nothing was done; try again."));
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    /// <summary>
    /// Admitted now, or refused <see cref="LeveeErrors.StoreUnavailable"/> at once: for a call sent from inside calls holding
    /// admissions, which can't give one back while it waits.
    /// </summary>
    public IAsyncDisposable AdmitNow() =>
        _admitted is null ? Admission.None
            : _admitted.Wait(0) ? new Admission(_admitted)
            : throw new OperationRefusedException(Error.Unavailable(LeveeErrors.StoreUnavailable,
                "Every identity connection a call may hold is held, some by the calls that sent this one, which can't give one back while it waits: nothing was done; try again."));

    private sealed class Admission(SemaphoreSlim? admitted) : IAsyncDisposable
    {
        public static Admission None { get; } = new(null);

        private SemaphoreSlim? _admitted = admitted;

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _admitted, null)?.Release();
            return ValueTask.CompletedTask;
        }
    }
}
