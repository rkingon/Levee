using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Testing;

/// <summary>
/// The billed vendor sends a test made, recorded in memory where the app records them in its database: what a test of an
/// adapter alone, outside any operation, asserts instead of a database. A send from an operation's handler is recorded
/// under that operation and its caller, one from a process's long step under the process and its caller; one from outside
/// both, under <c>(none)</c>.
/// </summary>
public sealed class BilledSendRecorder : IBilledSendLedger
{
    private readonly Lock _lock = new();
    private readonly List<BilledSend> _sends = [];

    internal BilledSendRecorder()
    {
    }

    /// <summary>Every send recorded, oldest first, each with its outcome once it ended.</summary>
    public IReadOnlyList<BilledSend> Sends
    {
        get
        {
            lock (_lock)
            {
                return [.. _sends];
            }
        }
    }

    bool IBilledSendLedger.RecordsOutsideOperations => true;

    Task<Error?> IBilledSendLedger.SendingAsync(BilledSendStart send, BilledFor? sentFor, CancellationToken ct)
    {
        lock (_lock)
        {
            _sends.Add(new BilledSend(send.Id, DateTimeOffset.UtcNow, send.Provider, send.Action, sentFor?.Operation ?? "(none)",
                sentFor?.Principal.Subject ?? "(none)", BilledOutcome.Unknown, null, null, MayHaveReached: true, null) { Connection = send.Connection, RetryOf = send.RetryOf, Origin = send.Origin });
        }
        return Task.FromResult<Error?>(null);
    }

    Task IBilledSendLedger.SentAsync(Guid id, BilledSendEnd end, BilledFor? sentFor)
    {
        lock (_lock)
        {
            var at = _sends.FindIndex(s => s.Id == id);
            if (at >= 0)
            {
                var sent = _sends[at];
                _sends[at] = sent with
                {
                    Outcome = end.Outcome, Status = end.Status, Failure = end.Failure, MayHaveReached = end.MayHaveReached, Elapsed = DateTimeOffset.UtcNow - sent.At,
                };
            }
        }
        return Task.CompletedTask;
    }
}

public static class BilledSendRecorderServiceCollectionExtensions
{
    /// <summary>
    /// Records the billed vendor sends of what <paramref name="services"/> composes in memory, in place of the database's
    /// record, and returns the recorder to assert: for a test of an adapter alone, whose billed sends are otherwise refused
    /// outside any operation's handler.
    /// </summary>
    public static BilledSendRecorder AddLeveeBilledSendRecorder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var recorder = new BilledSendRecorder();
        services.Replace(ServiceDescriptor.Singleton<IBilledSendLedger>(recorder));
        return recorder;
    }
}
