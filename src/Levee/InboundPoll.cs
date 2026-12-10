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

/// <summary>
/// What a poll reads: one connection (its root's name, its key, its namespace as the fan-out listed it), whole, or one of its
/// children (<see cref="Child"/>, empty for the connection whole), each its own cursor and lease.
/// </summary>
internal sealed record PollTarget(Guid Key, string Namespace, string? Root, string Child = "")
{
    public string Connection => Key.ToString("D");
}

/// <summary>A fan-out's listing: each target its roots and their children name, and the cursors as the same snapshot had them.</summary>
internal sealed record PollListing(IReadOnlyList<PollTarget> Targets, IReadOnlyList<PollCursor> Cursors);

/// <summary>
/// A source's connections polled: the fan-out, as the platform, finds each root <c>where</c> takes and sweeps the cursors no root
/// names; each poll takes its connection's lease in a short transaction, reads the vendor in none, then keeps the page and
/// advances the cursor in one transaction that holds the root for share, so a page is kept only as the connection it was read for.
/// </summary>
internal sealed partial class InboundPoller(IServiceScopeFactory scopes, Dispatcher dispatcher, IServiceProvider root, TimeProvider time, ILogger<InboundPoller> log)
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    /// <summary>
    /// The connections and children of <paramref name="source"/> due a poll, each given a poll job unless one is still to run; a
    /// cursor nothing names any longer is swept.
    /// </summary>
    public async Task<IReadOnlyList<PollTarget>> DueAsync(InboundSource source, CancellationToken ct) => await DueAsync(source, await ListAsync(source, ct), ct);

    /// <summary>
    /// The source's roots, their children and its cursors, in one snapshot: a cursor this sees nothing name is swept only as it
    /// was then. A child past its cadence's last age isn't listed.
    /// </summary>
    internal async Task<PollListing> ListAsync(InboundSource source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Inbox, "a vendor's connections", async (unit, token) =>
        {
            var targets = new List<PollTarget>();
            foreach (var polled in source.Options.Roots)
            {
                var roots = Roots(unit, source, polled);
                var listed = await roots.ListAsync(source.Name, polled, token);
                if (polled.Children is null)
                {
                    targets.AddRange(listed.Select(c => new PollTarget(c.Key, c.Binding.Namespace, polled.Name)));
                    continue;
                }
                var named = listed.ToDictionary(c => c.Key, c => c.Binding.Namespace);
                targets.AddRange((await roots.ChildrenAsync(source.Name, polled, listed, token))
                    .Where(c => Wait(source, c, now) is not null)
                    .Select(c => new PollTarget(c.Root, named[c.Root], polled.Name, c.Name)));
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return new PollListing(targets, await inbox.PollCursorsAsync(source.Name, token));
        }, ct);
    }

    /// <summary>The targets <paramref name="listing"/> names due a poll, each given a poll job; the cursors it names nothing for swept.</summary>
    internal async Task<IReadOnlyList<PollTarget>> DueAsync(InboundSource source, PollListing listing, CancellationToken ct)
    {
        var jobs = root.GetService<IInboundQueue>()?.Table ?? throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        var targets = listing.Targets.ToDictionary(t => (t.Namespace, t.Child));
        var dead = listing.Cursors.Where(c => !targets.ContainsKey((c.Namespace, c.Child))).ToList();
        var due = await OwnAsync((inbox, token) => inbox.PollDueAsync(jobs, source.Name, source.Options.Queue, listing.Targets, dead, source.Options.PollLease, token), ct);
        return [.. due.Select(n => targets[n])];
    }

    /// <summary>
    /// How long after a poll of <paramref name="child"/> the next is due: by its age, where the cadence is; null past the cadence's
    /// last age (or with no age to count), when it isn't polled.
    /// </summary>
    private static TimeSpan? Wait(InboundSource source, PolledChild child, DateTimeOffset now) =>
        source.Options.Poll!.Cadence is { Aged: true } cadence
            ? child.Age is { } from ? cadence.At(now - from) : null
            : source.Options.Poll.Every;

    /// <summary>One poll of the source's only root's connection <paramref name="connection"/>, whole.</summary>
    public Task<PollEnd> PollAsync(InboundSource source, Guid connection, CancellationToken ct) => PollAsync(source, connection, null, null, null, ct);

    /// <summary>
    /// One poll of <paramref name="connection"/> of the root named <paramref name="rootName"/> (or the only one), whole or its
    /// <paramref name="child"/>: its page kept and its cursor advanced, or nothing. Gone, before any vendor read, when that root,
    /// connection or child isn't one now, or the connection's namespace isn't <paramref name="listed"/> (as its fan-out listed it).
    /// </summary>
    public async Task<PollEnd> PollAsync(InboundSource source, Guid connection, string? rootName, string? listed, string? child, CancellationToken ct)
    {
        var (jobs, seal) = root.GetService<IInboundQueue>() is { Seal: { } sealing } held
            ? (held.Table, sealing)
            : throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        if (source.PolledRoot(rootName) is not { } polledRoot || (polledRoot.Children is null) != (child is null))
        {
            return PollEnd.Gone;
        }
        var named = connection.ToString("D");
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        if (await source.ConnectAsync(services.ServiceProvider, dispatcher, named, polledRoot, accepting: false, keyed: false, ct) is not { } polled
            || (listed is not null && polled.Binding.Namespace != listed))
        {
            return PollEnd.Gone;
        }
        InboundAcceptor.Fits(source, polled.Caller, polled.Binding);
        if (child is not null)
        {
            var found = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Inbox, "a vendor's connection", (unit, token) =>
                Roots(unit, source, polledRoot).ChildAsync(source.Name, polledRoot, connection, polled.Binding, child, locking: false, token), ct);
            if (found is null || Wait(source, found, time.GetUtcNow()) is null)
            {
                return PollEnd.Gone;
            }
        }
        var target = child ?? "";
        var lease = source.Options.PollLease;
        if (await OwnAsync((inbox, token) => inbox.PollClaimAsync(source.Name, polled.Binding.Namespace, target, named, lease, token), ct) is not { } claim)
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
                page = await source.PollAsync(services.ServiceProvider,
                    new InboundPoll(dispatcher, caller, connection, claim.Cursor, polled.Binding.Partition, polledRoot.Name, child), leased.Token);
            }
        }
        catch (OperationCanceledException) when (leased.IsCancellationRequested && !ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The app's bug: backed off as a refusal is, so it isn't read again every time.
            LogThrew(log, e, source.Name);
            return await RefusedAsync(source, polled, child, target, claim, ct);
        }
        // However it answered once its lease was cancelled, what it read is read again by the next poll.
        if (page is not { } read || (leased.IsCancellationRequested && !ct.IsCancellationRequested))
        {
            LogLapsed(log, source.Name);
            await ReleaseAsync(source, polled, target, claim, ct);
            return PollEnd.Lapsed;
        }
        if (!read.IsSuccess)
        {
            if (read.Error.Transient)
            {
                await ReleaseAsync(source, polled, target, claim, ct);
                return PollEnd.Failed;
            }
            LogRefused(log, source.Name, read.Error.Code);
            return await RefusedAsync(source, polled, child, target, claim, ct);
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
                if (await HeldAsync(unit, source, polled, child, token) is not (true, var wait))
                {
                    return (false, 0, 0, (IReadOnlyList<string>)[]);
                }
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                return await inbox.PollAcceptAsync(jobs, source.Name, polled.Binding, target, claim, read.Value.Cursor, wait, events, named, polled.Caller.Subject,
                    source.Options.Queue, source.Options.MaxAttempts, token);
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Nothing of the page was kept: the connection is polled again from the same cursor, at the next tick rather than past the lease.
            LogAcceptFailed(log, e, source.Name);
            await ReleaseAsync(source, polled, target, claim, ct);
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
    private async Task ReleaseAsync(InboundSource source, Connected polled, string child, PollClaim claim, CancellationToken ct)
    {
        try
        {
            await OwnAsync((inbox, token) => inbox.PollReleaseAsync(source.Name, polled.Binding.Namespace, child, claim, token), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogReleaseFailed(log, e, source.Name);
        }
    }

    /// <summary>
    /// A refused poll backed off as an accept is kept: <see cref="PollEnd.Lost"/> where its claim or child no longer holds, and
    /// <see cref="PollEnd.Failed"/>, its claim given up, where the back-off couldn't be written (a row moved to another partition, a
    /// lock not had in time).
    /// </summary>
    private async Task<PollEnd> RefusedAsync(InboundSource source, Connected polled, string? child, string target, PollClaim claim, CancellationToken ct)
    {
        try
        {
            if (!await BackOffAsync(source, polled, child, claim, ct))
            {
                LogLost(log, source.Name);
                return PollEnd.Lost;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogBackOffFailed(log, e, source.Name);
            await ReleaseAsync(source, polled, target, claim, ct);
            return PollEnd.Failed;
        }
        return PollEnd.Refused;
    }

    /// <summary>
    /// A refused poll's connection or child backed off, from the wait its age gives (or <c>every</c>), fenced as an accept is: one
    /// that changed since is the fan-out's to sweep.
    /// </summary>
    private Task<bool> BackOffAsync(InboundSource source, Connected polled, string? child, PollClaim claim, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's poll", async (unit, token) =>
        {
            if (await HeldAsync(unit, source, polled, child, token) is not (true, var wait))
            {
                return false;
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await inbox.PollRefusedAsync(source.Name, polled.Binding.Namespace, child ?? "", claim, wait ?? source.Options.Poll!.Every, token);
        }, ct);

    /// <summary>
    /// The root, held for share until the transaction ends, is still the connection the poll read as: the same row and owner
    /// (its namespace), the same caller, and <c>where</c> still takes it; and its <paramref name="child"/>, held too, still its
    /// own, taken by its <c>where</c>, its owner fitting and within its cadence's ages, when the next poll of it is due by its age
    /// then (null: at the next fan-out). A change racing this waits for it, or is what it reads.
    /// </summary>
    internal async Task<(bool Held, TimeSpan? Wait)> HeldAsync(IServiceProvider unit, InboundSource source, Connected polled, string? child, CancellationToken ct)
    {
        if (!await HeldAsync(unit, source, polled, ct))
        {
            return (false, null);
        }
        if (child is null)
        {
            return (true, null);
        }
        // The step its age is at as its page is kept, not as its read began: a read across a step's end keeps the later step's.
        return await Roots(unit, source, polled.Root!).ChildAsync(source.Name, polled.Root!, polled.Key, polled.Binding, child, locking: true, ct) is { } now
            && Wait(source, now, time.GetUtcNow()) is { } due
            ? (true, source.Options.Poll!.Cadence.Aged ? due : null)
            : (false, null);
    }

    /// <summary>The root alone held, as <see cref="HeldAsync(IServiceProvider, InboundSource, Connected, string, CancellationToken)"/> holds it: a held socket's.</summary>
    internal static async Task<bool> HeldAsync(IServiceProvider unit, InboundSource source, Connected polled, CancellationToken ct) =>
        await Roots(unit, source, polled.Root!).ReadAsync(source.Name, polled.Root!, polled.Key, accepting: false, keyed: false, locking: true, ct) is { } now
        && now.Binding == polled.Binding && now.Caller.Subject == polled.Caller.Subject;

    internal static IInboundRoots Roots(IServiceProvider unit, InboundSource source, InboundRoot root) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboundChecks.RootUnstored.Format(source.Name, root.Type.Name));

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s refused poll couldn't back off; its connection is polled again at the next tick")]
    private static partial void LogBackOffFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s poll couldn't release its connection; it's polled again once its lease ends")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, string source);
}
