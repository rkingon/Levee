namespace Levee;

/// <summary>
/// A subscription whose stream a reader can resume where it was, past a position of a durable, ordered source of its
/// changes (a feed, <c>HasFeed()</c>), rather than read what is again. Opt-in: a subscription handled by an
/// <see cref="ISubscriptionHandler{TSubscription, TItem}"/> is read whole each time it opens. Over HTTP each position
/// goes to the reader sealed and bound to who opened the stream, where and with what input; one that doesn't hold, has
/// expired or that the source no longer keeps opens the stream anew, the reader told to discard what it holds.
/// </summary>
[Brief("A live screen a reader resumes where it was",
    Shape = "IResumableSubscriptionHandler<TSubscription, TItem>: SubscribeAsync watches, reads what is and the position read with it in one read-only operation, yields each item then Resumable.At(position), then each change and its position; ResumeAsync watches, answers null when it no longer keeps the position, else the changes past it. Positions from a feed (FeedCursor), never \"where id > last\".",
    Index = "an `IResumableSubscriptionHandler` yielding `Resumable<TItem>.At(position)` after what it read",
    Doc = "docs/subscriptions.md#Resuming a stream")]
public interface IResumableSubscriptionHandler<in TSubscription, TItem>
    where TSubscription : ISubscription<TItem>
{
    /// <summary>
    /// Opened anew: watch, then what is, read in one read-only operation with the position it was read at, each item then
    /// <see cref="Resumable.At"/> that position (everything before the first position is what is, which a reader that
    /// breaks off before it reads again whole), then each change, each run of them followed by the position past it.
    /// </summary>
    IAsyncEnumerable<Resumable<TItem>> SubscribeAsync(TSubscription subscription, SubscriptionContext context, CancellationToken ct);

    /// <summary>
    /// Resumed past <paramref name="after"/>, a position this handler yielded to this reader: watch, then null where the
    /// source no longer keeps it (its retention passed it, or what the reader may see changed: a view revision the position
    /// carries), and the stream opens anew; else the changes past it, each run followed by its position. A replay that finds
    /// a gap as it reads yields <see cref="Resumable.Reset"/>, and the stream opens anew from there.
    /// </summary>
    Task<IAsyncEnumerable<Resumable<TItem>>?> ResumeAsync(TSubscription subscription, string after, SubscriptionContext context, CancellationToken ct);
}

/// <summary>
/// What a resumable subscription's handler yields: an item (yielded as it is), the position past what it yielded so far
/// (<see cref="Resumable.At"/>), or, in a replay, that what the reader holds can't be brought forward
/// (<see cref="Resumable.Reset"/>).
/// </summary>
public readonly record struct Resumable<TItem>
{
    private Resumable(ResumableKind kind, TItem item, string? position)
    {
        Kind = kind;
        Item = item;
        Position = position;
    }

    public ResumableKind Kind { get; }

    /// <summary>The item, for <see cref="ResumableKind.Item"/>.</summary>
    public TItem Item { get; }

    /// <summary>The source's position, for <see cref="ResumableKind.At"/>: the handler's own text, which only it reads.</summary>
    public string? Position { get; }

    public static implicit operator Resumable<TItem>(TItem item) => new(ResumableKind.Item, item, null);

    public static implicit operator Resumable<TItem>(ResumePoint point) =>
        point.Position is { } position ? new(ResumableKind.At, default!, position) : new(ResumableKind.Reset, default!, null);
}

/// <summary>Where a resumable subscription's stream is, beside its items: <c>yield return Resumable.At(position);</c>.</summary>
public static class Resumable
{
    /// <summary>
    /// The position past everything yielded before it: a reader resuming from it is sent what comes after. At most
    /// <see cref="MostPosition"/> characters; past a longer one, a reader that breaks off reads whole again.
    /// </summary>
    public static ResumePoint At(string position)
    {
        ArgumentException.ThrowIfNullOrEmpty(position);
        return new ResumePoint(position);
    }

    /// <summary>In a replay alone: the reader's position can't be brought forward, so the stream opens anew.</summary>
    public static ResumePoint Reset => default;

    /// <summary>The longest position a reader is handed: what it sends back as it resumes fits a header and a URL.</summary>
    public const int MostPosition = 1024;
}

/// <summary>A position, or a reset (<see cref="Resumable.Reset"/>), as a resumable handler yields it.</summary>
public readonly record struct ResumePoint
{
    internal ResumePoint(string position) => Position = position;

    /// <summary>The position; null for a reset.</summary>
    public string? Position { get; }
}

public enum ResumableKind
{
    Item,
    At,
    Reset,
}
