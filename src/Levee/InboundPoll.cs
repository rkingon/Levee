using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A vendor's connection read on a schedule into the inbox its webhook feeds, as a backstop for a delivery the webhook dropped,
/// or as the only way in for a vendor with none: each connection's events since its cursor, read as the connection, kept under
/// the event keys a webhook's deliveries are (so what both bring is one delivery), and processed by the source's hook.
/// </summary>
/// <typeparam name="TRecord">The source's record: what its hook processes, a webhook's or a poll's alike.</typeparam>
[Brief("A vendor's deliveries kept, processed as the connection with each write once, polled, replayed",
    Shape = "An IInboundPoll<TRecord> in a Projection, o.PolledBy<TPoll>(every), or o.PollFrom<TRoot>(where) with no webhook (an IInboundHook<TRecord> source): PollAsync reads past poll.Cursor via poll.ReadAsync, answering an InboundPage of InboundPolled(eventId, record). No cursor or poll job of the app's.",
    Index = "`o.PolledBy<TPoll>(every)`",
    Doc = "docs/inbound.md#Polled")]
public interface IInboundPoll<TRecord>
    where TRecord : class
{
    /// <summary>
    /// The connection's events since <see cref="InboundPoll.Cursor"/>, read through <see cref="InboundPoll.ReadAsync{TResult}"/>,
    /// and the cursor the next poll starts from. A refusal (<see cref="Error.Transient"/> false: a credential the vendor refused,
    /// its Forbidden) backs the connection off; a failure that may pass is polled again next time. The page's events are kept
    /// all together with the cursor it names, or none are and the cursor stays.
    /// </summary>
    Task<Result<InboundPage<TRecord>>> PollAsync(InboundPoll poll, CancellationToken ct);
}

/// <summary>One poll of one connection: which, where the last page ended, and its one way to the vendor, a read as the connection.</summary>
public sealed class InboundPoll
{
    private readonly Dispatcher _dispatcher;
    private readonly Principal _caller;

    internal InboundPoll(Dispatcher dispatcher, Principal caller, Guid connection, string? cursor, string? partition, string? root = null, string? child = null)
    {
        _dispatcher = dispatcher;
        _caller = caller;
        Connection = connection;
        Cursor = cursor;
        Partition = partition;
        Root = root;
        Child = child;
    }

    /// <summary>The root's key: the connection being polled.</summary>
    public Guid Connection { get; }

    /// <summary>The name of the root the connection is, where the source connects from several (<c>root:</c>); null for a source's only root.</summary>
    public string? Root { get; }

    /// <summary>
    /// The child of the connection being polled (<c>PolledPer</c>): the vendor's name for it (a number, a mailbox, a channel, a sent
    /// item), its cursor its own; null for a connection polled whole.
    /// </summary>
    public string? Child { get; }

    /// <summary>
    /// The partition the connection's root is bound to, as <see cref="InboundDelivery.Partition"/>: a read names whichever of
    /// its scopes it's billed in. Null for a connection bound otherwise.
    /// </summary>
    public string? Partition { get; }

    /// <summary>Where the last page accepted ended, as its <see cref="InboundPage{TRecord}.Cursor"/> named it; null before the first.</summary>
    public string? Cursor { get; }

    /// <summary>
    /// A read, sent as the connection and held to where its deliveries are bound, so a billed read is recorded in its scope.
    /// A write is refused: what the poll finds is processed by the source's hook.
    /// </summary>
    public Task<Result<TResult>> ReadAsync<TResult>(IOperation<TResult> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_dispatcher.Catalog.Find(read.GetType()) is { ReadOnly: false } write)
        {
            throw new InvalidOperationException(InboundChecks.PollWrites.Format(write.Name));
        }
        return _dispatcher.SendAsync(read, _caller, ct);
    }
}

/// <summary>A page of a connection's events, oldest first, and the cursor the next poll starts from (null: from the start again).</summary>
public sealed record InboundPage<TRecord>(IReadOnlyList<InboundPolled<TRecord>> Events, string? Cursor)
    where TRecord : class
{
    public IReadOnlyList<InboundPolled<TRecord>> Events { get; } = Events ?? throw new ArgumentNullException(nameof(Events));
}

/// <summary>
/// An event a poll found: the vendor's id for it, the one its webhook's delivery of it is named by, and its record. The id is
/// the connection's across its children (<c>PolledPer</c>): a vendor that numbers each child's events apart is named by the
/// child and its id, each escaped, on the poll and the webhook alike.
/// </summary>
public sealed record InboundPolled<TRecord>(string EventId, TRecord Record)
    where TRecord : class
{
    public string EventId { get; } = !string.IsNullOrWhiteSpace(EventId) ? EventId
        : throw new ArgumentException("A polled event is named by the vendor's id for it, as its webhook's delivery is.", nameof(EventId));

    public TRecord Record { get; } = Record ?? throw new ArgumentNullException(nameof(Record));
}

/// <summary>
/// A faked vendor's wire in this Host (Levee.Testing's), which holds the source's polls to what a test drives: a poll on the
/// schedule would take answers the test queued for its own sends. Held while any wire is and none was told to poll in the
/// background, read as the schedule is made and as each poll's job runs.
/// </summary>
internal sealed class InboundPollsHeld(Func<bool> held)
{
    public bool Held => held();

    public static bool Holds(IEnumerable<InboundPollsHeld> wires) => wires.ToList() is { Count: > 0 } all && all.All(w => w.Held);
}

/// <summary>How a poll of a connection ended.</summary>
internal enum PollEnd
{
    /// <summary>Its page kept and its cursor advanced.</summary>
    Accepted,

    /// <summary>No root, or one <c>where</c> leaves out: nothing to poll.</summary>
    Gone,

    /// <summary>Another poll holds it, or it's backing off.</summary>
    Held,

    /// <summary>Its lease ran out while it read: nothing kept.</summary>
    Lapsed,

    /// <summary>A failure that may pass: released for the next tick.</summary>
    Failed,

    /// <summary>Refused, or the poll threw: backed off.</summary>
    Refused,

    /// <summary>Its claim, cursor or root changed while it read: nothing kept.</summary>
    Lost,
}
