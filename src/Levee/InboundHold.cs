using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A vendor's push socket (Slack's Socket Mode, Discord's gateway), held open by one node at a time for its source's term
/// (<see cref="InboundOptions.HeldBy{TPort}"/>): the app's port derives it, marked <c>[Port(RunsLong = true)]</c>, and its adapter
/// connects, frames the vendor's envelopes into the inbox through <see cref="InboundSocket.AcceptAsync"/>, and reconnects
/// until its token ends. Levee runs it as a long step, its credential through <see cref="ICredentialHandover"/>.
/// </summary>
[Brief("A vendor that pushes over a socket held open (Slack's Socket Mode, Discord's gateway)",
    Shape = "[Port(RunsLong = true)] public interface <YourSocket> : IInboundSocket; in Application, its [Adapter(TakesCredentials = true)] opening the credential with handover.OpenAsync(this, socket.Connection, ...) and, in it, connecting, framing each envelope into await socket.AcceptAsync(<eventId>, <body>, <cursor>, t => <YourAck>(t), ct) and reconnecting until ct ends; o.HoldFrom<TRoot>(where) and o.HeldBy<<YourSocket>>(term, \"<your-socket-queue>\") on AddLeveeInbound. Never a hosted service holding it, or an ack sent before AcceptAsync.",
    Index = "`IInboundSocket`, held by `o.HeldBy<TPort>(term, queue)`",
    Doc = "docs/inbound.md#A held socket")]
public interface IInboundSocket
{
    /// <summary>
    /// Holds the vendor's socket for <see cref="InboundSocket.Connection"/> until <paramref name="ct"/> ends (its term's end, a
    /// holder taking over, its run cancelled): connected with the connection's credential, opened in this adapter's own call,
    /// each envelope handed to <see cref="InboundSocket.AcceptAsync"/>, reconnecting when the vendor ends the socket.
    /// </summary>
    Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct);
}

/// <summary>
/// One holder's term on a connection's socket, as its adapter is handed it: which connection, where a resume starts, and the one
/// way an envelope reaches the inbox, acknowledged only once it's kept.
/// </summary>
public sealed class InboundSocket
{
    private readonly InboundSocketHolder _holder;
    private readonly SocketHold _hold;
    private readonly int _maxBytes;
    private readonly CancellationTokenSource _ending;
    private readonly ILogger _log;
    private int _ended;

    internal InboundSocket(InboundSocketHolder holder, SocketHold hold, int maxBytes, CancellationTokenSource ending, ILogger log)
    {
        _holder = holder;
        _hold = hold;
        _maxBytes = maxBytes;
        _ending = ending;
        _log = log;
    }

    /// <summary>The root's key: the connection held, whose credential the adapter opens (<c>handover.OpenAsync(this, socket.Connection, ...)</c>).</summary>
    public Guid Connection => _hold.Connection;

    /// <summary>
    /// The cursor last kept with an envelope under any holder of the connection (a sequence, a session to resume): where a
    /// resume starts; null before the first. The adapter's own, never a credential.
    /// </summary>
    public string? Cursor => _hold.Cursor;

    /// <summary>Whether the hold ended because another holder took over, or its connection changed.</summary>
    internal bool Superseded { get; private set; }

    /// <summary>
    /// An envelope the vendor pushed, named by the vendor's id for its event, its body the source's record as the vendor wrote it,
    /// with <paramref name="cursor"/> where a resume would start after it, when the vendor has one. Kept before
    /// <paramref name="acknowledge"/> runs, which runs only once it's kept or was kept already: false, nothing acknowledged, once
    /// the hold has ended (another holder took over, its term ended, its connection changed, an envelope couldn't be kept: no
    /// event id, or a body over <see cref="InboundOptions.MaxBytes"/>), when the adapter returns. One at a time: a second waits for
    /// the first's acknowledgement.
    /// </summary>
    public async Task<bool> AcceptAsync(string eventId, ReadOnlyMemory<byte> body, string? cursor, Func<CancellationToken, Task>? acknowledge, CancellationToken ct)
    {
        try
        {
            await _hold.Acknowledging.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Never kept, so no envelope after it may be: the next would move the cursor past it.
            End(superseded: false);
            throw;
        }
        try
        {
            if (Volatile.Read(ref _ended) == 1 || _hold.Spent)
            {
                return false;
            }
            // An envelope that can't be kept ends the hold, whatever's wrong with it: one after it would move the cursor past it.
            if (Unkept(eventId, body) is { } why)
            {
                InboundSocketHolder.LogUnkept(_log, _hold.Source.Name, why);
                End(superseded: false);
                return false;
            }
            var answer = await _holder.AcceptAsync(_hold, eventId, body, cursor, ct);
            if (answer is not (SocketAnswer.Accepted or SocketAnswer.Duplicate))
            {
                End(superseded: answer is SocketAnswer.Superseded or SocketAnswer.Changed);
                return false;
            }
            if (acknowledge is not null)
            {
                try
                {
                    await acknowledge(ct);
                }
                catch
                {
                    // Kept, but the vendor wasn't told: it sends it again, a duplicate then, to whoever holds the connection next.
                    End(superseded: false);
                    throw;
                }
            }
            return true;
        }
        finally
        {
            _hold.Acknowledging.Release();
        }
    }

    private string? Unkept(string? eventId, ReadOnlyMemory<byte> body) =>
        string.IsNullOrWhiteSpace(eventId) ? "no event id"
        : body.Length > _maxBytes ? $"{body.Length} bytes, over its MaxBytes of {_maxBytes}"
        : null;

    /// <summary>The hold ended: nothing after this is kept, and the adapter's token is cancelled.</summary>
    internal void End(bool superseded)
    {
        Superseded |= superseded;
        _hold.Spend();
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            try
            {
                _ending.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}

/// <summary>How a holder's term ended.</summary>
internal enum HoldEnd
{
    /// <summary>Its term ended, or its run was cancelled: its claim released.</summary>
    Ended,

    /// <summary>Not taken: another holds the connection, or there's no such connection.</summary>
    Held,

    /// <summary>Another holder took over, or its connection changed or went.</summary>
    Superseded,

    /// <summary>Its adapter failed or threw.</summary>
    Failed,
}

/// <summary>The job a holder runs as: its table and id, and how it tells the queue it's alive.</summary>
internal sealed record SocketRun(string Jobs, long Job, Func<CancellationToken, Task> Heartbeat, TimeSpan HeartbeatEvery);

/// <summary>
/// A faked vendor in this Host (Levee.Testing's), which holds the supervisor of every held socket to what a test drives: a holder
/// on its own would take answers another test queued. Held while any is, unless a fake socket runs them in the background.
/// </summary>
internal sealed class InboundSocketsHeld(Func<bool> background)
{
    public bool Background => background();

    public static bool Holds(IEnumerable<InboundSocketsHeld> fakes) => fakes.ToList() is { Count: > 0 } all && !all.Any(f => f.Background);
}

internal sealed partial class InboundSocketHolder
{
    /// <summary>The term one holder holds the connection, at most.</summary>
    public static TimeSpan Term(InboundSource source) => source.Options.SocketTerm ?? source.Options.Socket!.Term;

    /// <summary>How long a claim is live unless renewed, never longer than the term.</summary>
    public static TimeSpan Lease(InboundSource source) => source.Options.SocketLease < Term(source) ? source.Options.SocketLease : Term(source);

    /// <summary>How often the supervisor looks: a quarter of the term, from a second to 30.</summary>
    public static TimeSpan Supervision(InboundSource source) => source.Options.SocketSupervision
        ?? TimeSpan.FromTicks(Math.Clamp(Term(source).Ticks / 4, TimeSpan.TicksPerSecond, 30 * TimeSpan.TicksPerSecond));

    /// <summary>How long before a term's end its successor is started: two of the supervisor's looks.</summary>
    public static TimeSpan Lead(InboundSource source) => Supervision(source) * 2;

    /// <summary>The longest a holder's job runs: its term, and a lease's time on each side for its take and its release.</summary>
    public static TimeSpan Timeout(InboundSource source) => Term(source) + (Lease(source) * 2);

    /// <summary>
    /// One holder's term on <paramref name="connection"/>: its claim taken (over <paramref name="over"/>, the claim it was started
    /// to take over), kept live and fenced, the port's adapter run as a long step as the connection's caller where it's bound,
    /// and the claim released as it ends, however it ends. <paramref name="run"/> is its job's; null for a test that holds it.
    /// </summary>
    public async Task<HoldEnd> HoldAsync(InboundSource source, Guid connection, Guid? over, SocketRun? run, CancellationToken ct)
    {
        var holding = source.Options.Socket ?? throw new ArgumentException($"The inbound source {source.Name} holds no socket.", nameof(source));
        var (term, lease) = (Term(source), Lease(source));
        // On this node's clock, from before the take: no later than the database's own end of the term.
        var started = Stopwatch.GetTimestamp();
        if (await TakeAsync(source, connection, over, lease, term, ct) is not { } hold)
        {
            LogNotTaken(log, source.Name);
            return HoldEnd.Held;
        }
        // Where its credential is read: the connection's own scope, its partition, or the platform's. A parent's level reads
        // only in a read-only transaction, which can't hold the claim for share; its start refused that already.
        var binding = hold.Connected.Binding;
        if (binding.Parent is not null)
        {
            await ReleaseQuietlyAsync(hold);
            throw new InvalidOperationException(InboundChecks.HeldUnderParent.Format(source.Name, source.Options.Root!.Type.Name));
        }
        WorkScope? scope = (binding.Scope ?? binding.Partition) is { } key ? new WorkScope(key, ReadOnly: false) : null;
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ending.CancelAfter(term - Stopwatch.GetElapsedTime(started) is { Ticks: > 0 } left ? left : TimeSpan.Zero);
        var socket = new InboundSocket(this, hold, source.Options.MaxBytes, ending, log);
        await using var spent = ending.Token.Register(() => socket.End(superseded: false));
        var renewing = RenewAsync(source, hold, lease, socket, ending.Token);
        // A copy of its own, held where its deliveries are bound: what the long step runs as, and its credential is read as.
        var caller = hold.Connected.Caller with { };
        if (scope is not null)
        {
            Dispatcher.Confine(caller, scope);
        }
        var fenced = new ProcessRun(run?.Jobs ?? "levee_inbound_socket", run?.Job ?? 0, (unit, t) => FenceAsync(unit, hold, t), seal: null);
        var context = new ProcessContext(caller, scope?.Key, attempt: 1, dispatcher, (_, step, t) => step(t), sealedResults: false, fenced, run?.Heartbeat,
            new LongSteps(root, scope, run?.HeartbeatEvery ?? lease, log, ending.Token) { Holds = (source.Options.Root!.Type, connection) });
        LogHeld(log, source.Name, term);
        var end = HoldEnd.Ended;
        try
        {
            var held = await holding.Hold(context, socket, ending.Token);
            if (!held.IsSuccess)
            {
                LogRefused(log, source.Name, held.Error.Code);
                end = HoldEnd.Failed;
            }
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
        }
        catch (AttemptSuperseded)
        {
            end = HoldEnd.Superseded;
        }
        catch (Exception e)
        {
            LogThrew(log, e, source.Name);
            end = HoldEnd.Failed;
        }
        finally
        {
            socket.End(superseded: false);
            await renewing;
            await ReleaseQuietlyAsync(hold);
        }
        return end == HoldEnd.Ended && socket.Superseded ? HoldEnd.Superseded : end;
    }

    /// <summary>
    /// The hold's claim kept live, a lease at a time, while its root is still the connection it was taken as: a root gone, moved
    /// or left out by <c>where</c> ends it here, envelope or none. A renewal that throws is tried again until the lease would lapse.
    /// </summary>
    private async Task RenewAsync(InboundSource source, SocketHold hold, TimeSpan lease, InboundSocket socket, CancellationToken ct)
    {
        var renewed = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                await Task.Delay(lease / 3, ct);
                var kept = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's socket", async (unit, token) =>
                {
                    if (hold.Spent || !await InboundPoller.HeldAsync(unit, source, hold.Connection, hold.Connected, token))
                    {
                        return false;
                    }
                    var inbox = unit.GetRequiredService<IInbox>();
                    await inbox.OwnAsync(token);
                    return await inbox.SocketRenewAsync(source.Name, hold.Namespace, hold.Claim, lease, token) is not null;
                }, ct);
                if (!kept)
                {
                    LogLost(log, source.Name);
                    socket.End(superseded: true);
                    return;
                }
                renewed = Stopwatch.GetTimestamp();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                LogRenewFailed(log, e, source.Name);
                if (Stopwatch.GetElapsedTime(renewed) >= lease)
                {
                    socket.End(superseded: false);
                    return;
                }
            }
        }
    }

    /// <summary>The claim held for share in the credential's own transaction: a holder superseded or lapsed opens nothing.</summary>
    private static async Task FenceAsync(IServiceProvider unit, SocketHold hold, CancellationToken ct)
    {
        var inbox = unit.GetRequiredService<IInbox>();
        await inbox.OwnAsync(ct);
        await inbox.SocketFenceAsync(hold.Source.Name, hold.Namespace, hold.Claim, ct);
    }

    private async Task ReleaseQuietlyAsync(SocketHold hold)
    {
        // Not the run's token, which may be what ended it: released at once, so the next holder needn't wait for the lease.
        using var releasing = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await ReleaseAsync(hold, releasing.Token);
        }
        catch (OperationCanceledException)
        {
            LogReleaseFailed(log, new TimeoutException("The release took longer than 10 seconds."), hold.Source.Name);
        }
    }

    /// <summary>
    /// The source's connections given a holder where one is due (none, a lapsed claim, a term ending), as the platform; a claim
    /// row no root names that its listing saw dead is swept. Answers the connections given one.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> SuperviseAsync(InboundSource source, CancellationToken ct)
    {
        var holding = source.Options.Socket ?? throw new ArgumentException($"The inbound source {source.Name} holds no socket.", nameof(source));
        var jobs = root.GetService<IInboundQueue>()?.Table ?? throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        // The roots and the claims in one snapshot: a claim this sees no root name is swept only as it was then.
        var (listed, rows) = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true) { Snapshot = true }, Inbox, "a vendor's held sockets", async (unit, token) =>
        {
            var roots = await InboundPoller.Roots(unit, source).ListAsync(source.Name, source.Options.Root!, token);
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return (roots, await inbox.SocketHoldersAsync(source.Name, token));
        }, ct);
        var named = listed.ToDictionary(c => c.Binding.Namespace, c => c.Key, StringComparer.Ordinal);
        var unnamed = rows.Where(r => !named.ContainsKey(r.Namespace)).ToList();
        var due = await OwnAsync((inbox, token) => inbox.SocketDueAsync(jobs, source.Name, holding.Queue, [.. named.Select(n => (n.Key, n.Value.ToString("D")))],
            unnamed, Lead(source), Lease(source), token), ct);
        return [.. due.Select(n => named[n])];
    }

    [LoggerMessage(Level = LogLevel.Error,
        Message = "{Source}'s socket brought an envelope with {Why}: it isn't kept or acknowledged, and its holder ends")]
    internal static partial void LogUnkept(ILogger logger, string source, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Source}'s socket is held here for up to {Term}")]
    private static partial void LogHeld(ILogger logger, string source, TimeSpan term);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Source}'s socket wasn't taken: another holds it, or its connection is gone")]
    private static partial void LogNotTaken(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s socket adapter answered {Code}; its holder ends, and the supervisor starts the next")]
    private static partial void LogRefused(ILogger logger, string source, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Source}'s socket adapter threw; its holder ends, and the supervisor starts the next")]
    private static partial void LogThrew(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Source}'s held socket lost its claim (taken over, lapsed or past its term), or its connection changed; its holder ends")]
    private static partial void LogLost(ILogger logger, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s held socket couldn't renew its claim; tried again until its lease would lapse")]
    private static partial void LogRenewFailed(ILogger logger, Exception exception, string source);
}
