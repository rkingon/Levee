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
    Shape = "An IInboundPoll<TRecord> in a Projection, o.PolledBy<TPoll>(every) beside ConnectFrom, or o.PollFrom<TRoot>(where) for a vendor with no webhook (an IInboundHook<TRecord> source): PollAsync reads past poll.Cursor through poll.ReadAsync, answering an InboundPage of InboundPolled(event id, record) and the next cursor. No cursor or poll job of the app's.",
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

    internal InboundPoll(Dispatcher dispatcher, Principal caller, Guid connection, string? cursor, string? partition)
    {
        _dispatcher = dispatcher;
        _caller = caller;
        Connection = connection;
        Cursor = cursor;
        Partition = partition;
    }

    /// <summary>The root's key: the connection being polled.</summary>
    public Guid Connection { get; }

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

/// <summary>An event a poll found: the vendor's id for it, the one its webhook's delivery of it is named by, and its record.</summary>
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

/// <summary>A fan-out's listing: each connection its roots name, by namespace, and the cursors as the same snapshot had them.</summary>
internal sealed record PollListing(IReadOnlyDictionary<string, Guid> Connections, IReadOnlyList<PollCursor> Cursors);

/// <summary>
/// A source's connections polled: the fan-out, as the platform, finds each root <c>where</c> takes and sweeps the cursors no root
/// names; each poll takes its connection's lease in a short transaction, reads the vendor in none, then keeps the page and
/// advances the cursor in one transaction that holds the root for share, so a page is kept only as the connection it was read for.
/// </summary>
internal sealed partial class InboundPoller(IServiceScopeFactory scopes, Dispatcher dispatcher, IServiceProvider root, ILogger<InboundPoller> log)
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    /// <summary>
    /// The connections of <paramref name="source"/> due a poll, each given a poll job unless one is still to run; a cursor no
    /// root names any longer is swept.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> DueAsync(InboundSource source, CancellationToken ct) => await DueAsync(source, await ListAsync(source, ct), ct);

    /// <summary>The source's roots and its cursors, in one snapshot: a cursor this sees no root name is swept only as it was then.</summary>
    internal async Task<PollListing> ListAsync(InboundSource source, CancellationToken ct)
    {
        var (listed, cursors) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Inbox, "a vendor's connections", async (unit, token) =>
        {
            var roots = await Roots(unit, source).ListAsync(source.Name, source.Options.Root!, token);
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return (roots, await inbox.PollCursorsAsync(source.Name, token));
        }, ct);
        return new(listed.ToDictionary(c => c.Binding.Namespace, c => c.Key, StringComparer.Ordinal), cursors);
    }

    /// <summary>The connections <paramref name="listing"/> names due a poll, each given a poll job; the cursors it names no root for swept.</summary>
    internal async Task<IReadOnlyList<Guid>> DueAsync(InboundSource source, PollListing listing, CancellationToken ct)
    {
        var jobs = root.GetService<IInboundQueue>()?.Table ?? throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        var keys = listing.Connections;
        var dead = listing.Cursors.Where(c => !keys.ContainsKey(c.Namespace)).ToList();
        var due = await OwnAsync((inbox, token) => inbox.PollDueAsync(jobs, source.Name, source.Options.Queue, [.. keys.Select(k => (k.Key, k.Value.ToString("D")))],
            dead, source.Options.PollLease, token), ct);
        return [.. due.Select(n => keys[n])];
    }

    /// <summary>One poll of <paramref name="connection"/>: its page kept and its cursor advanced, or nothing.</summary>
    public async Task<PollEnd> PollAsync(InboundSource source, Guid connection, CancellationToken ct)
    {
        var (jobs, seal) = root.GetService<IInboundQueue>() is { Seal: { } sealing } held
            ? (held.Table, sealing)
            : throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        var named = connection.ToString("D");
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        if (await source.ConnectAsync(services.ServiceProvider, dispatcher, named, accepting: false, keyed: false, ct) is not { } polled)
        {
            return PollEnd.Gone;
        }
        InboundAcceptor.Fits(source, polled.Caller, polled.Binding);
        var lease = source.Options.PollLease;
        if (await OwnAsync((inbox, token) => inbox.PollClaimAsync(source.Name, polled.Binding.Namespace, named, lease, token), ct) is not { } claim)
        {
            return PollEnd.Held;
        }
        // The vendor is read in no transaction, and stops before the lease passes: past it, another poll may hold the connection.
        using var leased = CancellationTokenSource.CreateLinkedTokenSource(ct);
        leased.CancelAfter(lease * 0.8);
        var caller = polled.Caller with { };
        Dispatcher.BindToDelivery(caller, polled.Binding);
        Result<PolledPage>? page = null;
        try
        {
            // Held across the poll's awaits, as a delivery's hook is: a Composition service it calls that sends as its own is refused.
            using (AmbientOperation.Deliver(caller, $"{source.Options.Poll!.Type.Name}.PollAsync"))
            {
                page = await source.PollAsync(services.ServiceProvider, new InboundPoll(dispatcher, caller, connection, claim.Cursor, polled.Binding.Partition), leased.Token);
            }
        }
        catch (OperationCanceledException) when (leased.IsCancellationRequested && !ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The app's bug: backed off as a refusal is, so it isn't read again every time.
            LogThrew(log, e, source.Name);
            await BackOffAsync(source, connection, polled, claim, ct);
            return PollEnd.Refused;
        }
        // However it answered once its lease was cancelled, what it read is read again by the next poll.
        if (page is not { } read || (leased.IsCancellationRequested && !ct.IsCancellationRequested))
        {
            LogLapsed(log, source.Name);
            await ReleaseAsync(source, polled, claim, ct);
            return PollEnd.Lapsed;
        }
        if (!read.IsSuccess)
        {
            if (read.Error.Transient)
            {
                await ReleaseAsync(source, polled, claim, ct);
                return PollEnd.Failed;
            }
            LogRefused(log, source.Name, read.Error.Code);
            await BackOffAsync(source, connection, polled, claim, ct);
            return PollEnd.Refused;
        }
        bool kept;
        int accepted, duplicates;
        IReadOnlyList<string> reopened;
        try
        {
            var events = read.Value.Events.Select(e =>
            {
                var (kind, key) = InboxEntry.Key(e.EventId, e.Body, byBody: false);
                return (Guid.CreateVersion7(), kind, key, InboxEntry.Payload(seal, e.Body));
            }).ToList();
            (kept, accepted, duplicates, reopened) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's poll", async (unit, token) =>
            {
                if (!await HeldAsync(unit, source, connection, polled, token))
                {
                    return (false, 0, 0, (IReadOnlyList<string>)[]);
                }
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                return await inbox.PollAcceptAsync(jobs, source.Name, polled.Binding, claim, read.Value.Cursor, events, named, polled.Caller.Subject,
                    source.Options.Queue, source.Options.MaxAttempts, token);
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Nothing of the page was kept: the connection is polled again from the same cursor, at the next tick rather than past the lease.
            LogAcceptFailed(log, e, source.Name);
            await ReleaseAsync(source, polled, claim, ct);
            return PollEnd.Failed;
        }
        if (!kept)
        {
            LogLost(log, source.Name);
            return PollEnd.Lost;
        }
        for (var i = 0; i < accepted; i++)
        {
            Telemetry.Delivery(source.Name, "accepted", log);
        }
        foreach (var key in reopened)
        {
            InboundLogs.Reopened(log, source.Name, key);
        }
        for (var i = 0; i < duplicates; i++)
        {
            Telemetry.Delivery(source.Name, "duplicate", log);
        }
        return PollEnd.Accepted;
    }

    /// <summary>The claim given up, so the next tick polls the connection again; best effort, since its lease ends anyway.</summary>
    private async Task ReleaseAsync(InboundSource source, Connected polled, PollClaim claim, CancellationToken ct)
    {
        try
        {
            await OwnAsync((inbox, token) => inbox.PollReleaseAsync(source.Name, polled.Binding.Namespace, claim, token), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogReleaseFailed(log, e, source.Name);
        }
    }

    /// <summary>A refused poll's connection backed off, fenced as an accept is: one that changed since is the fan-out's to sweep.</summary>
    private Task<bool> BackOffAsync(InboundSource source, Guid connection, Connected polled, PollClaim claim, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's poll", async (unit, token) =>
        {
            if (!await HeldAsync(unit, source, connection, polled, token))
            {
                return false;
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await inbox.PollRefusedAsync(source.Name, polled.Binding.Namespace, claim, source.Options.Poll!.Every, token);
        }, ct);

    /// <summary>
    /// The root, held for share until the transaction ends, is still the connection the poll read as: the same row and owner
    /// (its namespace), the same caller, and <c>where</c> still takes it. A change racing this waits for it, or is what it reads.
    /// </summary>
    internal static async Task<bool> HeldAsync(IServiceProvider unit, InboundSource source, Guid connection, Connected polled, CancellationToken ct) =>
        await Roots(unit, source).ReadAsync(source.Name, source.Options.Root!, connection, accepting: false, keyed: false, locking: true, ct) is { } now
        && now.Binding == polled.Binding && now.Caller.Subject == polled.Caller.Subject;

    internal static IInboundRoots Roots(IServiceProvider unit, InboundSource source) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboundChecks.RootUnstored.Format(source.Name, source.Options.Root!.Type.Name));

    /// <summary><paramref name="run"/> in a transaction of Levee's own bookkeeping of deliveries, as the platform, committed once it returns.</summary>
    private Task<T> OwnAsync<T>(Func<IInbox, CancellationToken, Task<T>> run, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's poll", async (unit, token) =>
        {
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await run(inbox, token);
        }, ct);

    private Task<bool> OwnAsync(Func<IInbox, CancellationToken, Task> run, CancellationToken ct) =>
        OwnAsync<bool>(async (inbox, token) =>
        {
            await run(inbox, token);
            return true;
        }, ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s poll ran past its lease; nothing it read is kept, and the connection is polled again")]
    private static partial void LogLapsed(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Source}'s poll threw; the connection is backed off")]
    private static partial void LogThrew(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s poll was refused ({Code}); the connection is backed off")]
    private static partial void LogRefused(ILogger logger, string source, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Source}'s poll lost its connection's lease, or the connection changed, while it read; nothing it read is kept")]
    private static partial void LogLost(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s polled page couldn't be kept; none of it is, and the connection is polled again from the same cursor")]
    private static partial void LogAcceptFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s poll couldn't release its connection; it's polled again once its lease ends")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, string source);
}
