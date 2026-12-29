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
    /// As <see cref="AdmitAsync"/>, given up once <paramref name="until"/> is canceled (null then), after one try that waits on
    /// nothing; <paramref name="ct"/> canceled is a cancellation.
    /// </summary>
    public async Task<IAsyncDisposable?> TryAdmitAsync(CancellationToken until, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_admitted is null)
        {
            return Admission.None;
        }
        if (_admitted.Wait(0))
        {
            return new Admission(_admitted);
        }
        Interlocked.Increment(ref _waiting);
        try
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(until, ct);
            await _admitted.WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
        return new Admission(_admitted);
    }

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
