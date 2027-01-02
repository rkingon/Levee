using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Inbound;

/// <summary>
/// What a poll reads: one connection (its root's name, its key, its namespace as the fan-out listed it), whole, or one of its
/// children (<see cref="Child"/>, empty for the connection whole), each its own cursor and lease.
/// </summary>
internal sealed record PollTarget(Guid Key, string Namespace, string? Root, string Child = "")
{
    public string Connection => Key.ToString("D");
}

/// <summary>
/// A fan-out's listing, all of it one snapshot: each target its roots and their children name, the namespaces of the roots
/// <c>where</c> took, the cursors, and of those each whose row stands (whatever <c>where</c> makes of it), its root's grant.
/// </summary>
internal sealed record PollListing(IReadOnlyList<PollTarget> Targets, IReadOnlySet<string> Listed, IReadOnlyList<PollCursor> Cursors,
    IReadOnlyDictionary<string, RootGrant?> Standing);

/// <summary>
/// A source's connections polled: the fan-out, as the platform, finds each root <c>where</c> takes and sweeps the cursors whose
/// row is gone or rebound, or whose consent is superseded, never one whose root <c>where</c> leaves out; each poll takes its
/// connection's lease bound to its root's grant and consent with the root held, reads the vendor in no transaction under that
/// consent alone, then keeps the page and advances the cursor in one transaction that holds the root for share, so a page is kept
/// only as the connection and consent it was read for.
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
    /// The source's roots, their children, its cursors and the rows they stand for, in one snapshot: a cursor is swept only as it
    /// was then. A child past its cadence's last age isn't listed.
    /// </summary>
    internal async Task<PollListing> ListAsync(InboundSource source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await Listing(dispatcher, source, Inbox, "a vendor's connections", async (unit, token) =>
        {
            var targets = new List<PollTarget>();
            var took = new HashSet<string>(StringComparer.Ordinal);
            foreach (var polled in source.Options.Roots)
            {
                var roots = Roots(unit, source, polled);
                var listed = await roots.ListAsync(source.Name, polled, token);
                took.UnionWith(listed.Select(c => c.Binding.Namespace));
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
            var cursors = await inbox.PollCursorsAsync(source.Name, token);
            var keys = cursors.Select(c => Guid.TryParseExact(c.Connection, "D", out var key) ? key : (Guid?)null).OfType<Guid>().ToHashSet();
            var standing = new Dictionary<string, RootGrant?>(StringComparer.Ordinal);
            foreach (var polled in source.Options.Roots)
            {
                foreach (var (_, binding, grant) in await Roots(unit, source, polled).StandingAsync(source.Name, polled, keys, token))
                {
                    standing[binding.Namespace] = grant;
                }
            }
            return new PollListing(targets, took, cursors, standing);
        }, ct);
    }

    /// <summary>
    /// The targets <paramref name="listing"/> names due a poll, each given a poll job. A cursor whose row is gone or rebound to
    /// another owner or holder is swept, and a child's no longer listed under a root <c>where</c> took (children come and go, and
    /// age out); every other standing cursor is handed with its root's grant, swept only where the consent it was read under no
    /// longer stands. One whose root <c>where</c> leaves out is kept, as it was, for when the root returns.
    /// </summary>
    internal async Task<IReadOnlyList<PollTarget>> DueAsync(InboundSource source, PollListing listing, CancellationToken ct)
    {
        var jobs = root.GetService<IInboundQueue>()?.Table ?? throw new InvalidOperationException(InboxChecks.Unsealed.Format(source.Name));
        var targets = listing.Targets.ToDictionary(t => (t.Namespace, t.Child));
        bool Dead(PollCursor c) => !listing.Standing.ContainsKey(c.Namespace)
            || (c.Child.Length > 0 && listing.Listed.Contains(c.Namespace) && !targets.ContainsKey((c.Namespace, c.Child)));
        var dead = listing.Cursors.Where(Dead).ToList();
        var standing = listing.Cursors.Where(c => !Dead(c)).Select(c => (c, listing.Standing[c.Namespace])).ToList();
        var due = await OwnAsync((inbox, token) => inbox.PollDueAsync(jobs, source.Name, source.Options.Queue, listing.Targets, dead, standing, source.Options.PollLease, token), ct);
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
            : throw new InvalidOperationException(InboxChecks.Unsealed.Format(source.Name));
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
            var found = await dispatcher.InUnitAsync(Reaching(polled.Binding, readOnly: true), Inbox, "a vendor's connection", (unit, token) =>
                Roots(unit, source, polledRoot).ChildAsync(source.Name, polledRoot, connection, polled.Binding, child, locking: false, token), ct);
            if (found is null || Wait(source, found, time.GetUtcNow()) is null)
            {
                return PollEnd.Gone;
            }
        }
        var target = child ?? "";
        var lease = source.Options.PollLease;
        // Taken with the root held as the poll found it, its grant too: a claimant that found an older grant never reads, or
        // forgets, the cursor of the one on the row now.
        var (rooted, claim) = await dispatcher.InUnitAsync(Reaching(polled.Binding), Inbox, "a vendor's poll", async (unit, token) =>
        {
            if (!await HeldAsync(unit, source, polled, token))
            {
                return (false, (PollClaim?)null);
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return (true, await inbox.PollClaimAsync(source.Name, polled.Binding.Namespace, target, named, lease, polled.Grant, token));
        }, ct);
        if (!rooted)
        {
            return PollEnd.Gone;
        }
        if (claim is null)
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
            using (polled.Grant is { } grant ? PolledConsent.Enter(new PolledConsent(grant.Row, grant.Grant, claim.Consents ?? new Dictionary<string, long>())) : null)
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
            (kept, accepted, duplicates, reopened) = await dispatcher.InUnitAsync(Reaching(polled.Binding), Inbox, "a vendor's poll", async (unit, token) =>
            {
                if (await HeldAsync(unit, source, polled, child, token) is not (true, var wait))
                {
                    return (false, 0, 0, (IReadOnlyList<string>)[]);
                }
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                return await inbox.PollAcceptAsync(jobs, source.Name, polled.Binding, target, claim, read.Value.Cursor, wait, events, named, polled.Caller.Subject,
                    source.Options.Queue, source.Options.MaxAttempts, polled.Grant, token);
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
            return await LostAsync(source, polled, target, claim, ct);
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

    /// <summary>
    /// Nothing kept: the claim given up too, since a root no longer as read (out of <c>where</c>, moved) fails the check before
    /// the store releases anything, and a claim left to its lease answers every poll until then as held.
    /// </summary>
    private async Task<PollEnd> LostAsync(InboundSource source, Connected polled, string child, PollClaim claim, CancellationToken ct)
    {
        LogLost(log, source.Name);
        await ReleaseAsync(source, polled, child, claim, ct);
        return PollEnd.Lost;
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
                return await LostAsync(source, polled, target, claim, ct);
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
        dispatcher.InUnitAsync(Reaching(polled.Binding), Inbox, "a vendor's poll", async (unit, token) =>
        {
            if (await HeldAsync(unit, source, polled, child, token) is not (true, var wait))
            {
                return false;
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await inbox.PollRefusedAsync(source.Name, polled.Binding.Namespace, child ?? "", claim, wait ?? source.Options.Poll!.Every, polled.Grant, token);
        }, ct);

    /// <summary>
    /// The root, held for share until the transaction ends, is still the connection the poll read as: the same row and owner
    /// (its namespace), the same caller and grant, and <c>where</c> still takes it; and its <paramref name="child"/>, held too, still its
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

    /// <summary>
    /// <paramref name="list"/> in a read-only unit of Levee's own, as the platform: in the one that proved the source's roots afresh
    /// when none is held by holder, otherwise in one reaching every holder, so a warm Host never lists a held table as unheld and
    /// sweeps what it didn't see.
    /// </summary>
    internal static async Task<T> Listing<T>(Dispatcher dispatcher, InboundSource source, Principal platform, string what,
        Func<IServiceProvider, CancellationToken, Task<T>> list, CancellationToken ct)
    {
        var (held, listed) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), platform, what, async (unit, token) =>
        {
            foreach (var root in source.Options.Roots)
            {
                if (await Roots(unit, source, root).HeldAsync(source.Name, root, fresh: true, token))
                {
                    return (true, default(T));
                }
            }
            return (false, await list(unit, token));
        }, ct);
        return held ? await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { EveryHolder = true }, platform, what, list, ct) : listed!;
    }

    /// <summary>A unit of Levee's own, as the platform, reaching every holder's rows only where <paramref name="binding"/> is a held row's.</summary>
    internal static WorkScope Reaching(InboundBinding binding, bool readOnly = false) => new(null, readOnly) { EveryHolder = binding.Holder is not null };

    /// <summary>
    /// The root alone held, as <see cref="HeldAsync(IServiceProvider, InboundSource, Connected, string, CancellationToken)"/> holds it: a
    /// held socket's. Its partition held first, before the root: one ended holds nothing, so no poll, socket or envelope goes on for it.
    /// </summary>
    internal static async Task<bool> HeldAsync(IServiceProvider unit, InboundSource source, Connected polled, CancellationToken ct) =>
        await unit.GetRequiredService<IInbox>().LiveAsync(polled.Binding, ct)
        && await Roots(unit, source, polled.Root!).ReadAsync(source.Name, polled.Root!, polled.Key, accepting: false, keyed: false, locking: true, ct) is { } now
        && now.Binding == polled.Binding && now.Caller.Subject == polled.Caller.Subject && now.Grant == polled.Grant;

    internal static IInboundRoots Roots(IServiceProvider unit, InboundSource source, InboundRoot root) =>
        unit.GetService<IInboundRoots>() ?? throw new InvalidOperationException(InboxChecks.RootUnstored.Format(source.Name, root.Type.Name));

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s refused poll couldn't back off; its claim is given up, or ends with its lease")]
    private static partial void LogBackOffFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s poll couldn't release its connection; it's polled again once its lease ends")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, string source);
}
