namespace Levee;

/// <summary>That something of <see cref="Kind"/> changed, in <see cref="Scope"/>: a hint to read again, never the data.</summary>
public sealed record ChangeSignal(string Kind, string? Key, string? Scope);

/// <summary>
/// Change notifications, the store's own: raised inside an operation and delivered when it commits, never if it rolls
/// back; watched by a subscription in the scope it was opened in. A subscription that pushes what changed reads it again
/// through the signal, so a signal carries a kind and a key, never a row. The listening connection is Levee's: an app
/// opens none of its own (LEVEE018).
/// </summary>
[Brief("A live screen",
    Shape = "The operation that changes something raises a signal (RaiseAsync), delivered only if it commits, and the subscription's handler watches (WatchAsync) and reads again. A signal is a kind and a key, never the data.",
    Index = "`IChangeSignals.RaiseAsync` in the write, `WatchAsync` in the subscription",
    Doc = "docs/subscriptions.md#Following changes")]
public interface IChangeSignals
{
    /// <summary>
    /// Raises <paramref name="kind"/> in the operation's own scope, delivered when it commits. An unscoped operation's is heard
    /// only by unscoped watchers; a platform operation has no scope of its own, so it names one with the other overload.
    /// </summary>
    Task RaiseAsync(string kind, string? key, CancellationToken ct);

    /// <summary>As <see cref="RaiseAsync(string, string?, CancellationToken)"/>, into <paramref name="scope"/>: a platform operation's, changing one scope's rows.</summary>
    Task RaiseAsync(string kind, string? key, string scope, CancellationToken ct);

    /// <summary>
    /// The signals of <paramref name="kind"/> in the subscription's own scope (every scope's, for a platform subscription),
    /// as they commit: called from a subscription's handler, scoped by what the dispatcher authorized it for. It returns once
    /// Levee is listening, so watch, then read what's there, then follow the signals, and nothing that commits between is
    /// missed. A signal whose <see cref="ChangeSignal.Key"/> is null means anything of the kind may have changed (the
    /// listening connection dropped and came back, say): read again.
    /// </summary>
    Task<IAsyncEnumerable<ChangeSignal>> WatchAsync(string kind, CancellationToken ct);
}
