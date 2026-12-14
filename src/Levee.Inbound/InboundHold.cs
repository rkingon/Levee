using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Inbound;

/// <summary>The job a holder runs as: its table and id, and how it tells the queue it's alive.</summary>
internal sealed record SocketRun(string Jobs, long Job, Func<CancellationToken, Task> Heartbeat, TimeSpan HeartbeatEvery);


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
        WorkScope? scope = (binding.Scope ?? binding.Partition) is { } key ? new WorkScope(key, ReadOnly: false) { Holder = binding.Holder } : null;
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
            new LongSteps(source.Name, root, scope, run?.HeartbeatEvery ?? lease, log, ending.Token) { Holds = (source.Options.Root!.Type, connection) });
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
                var kept = await dispatcher.InUnitAsync(InboundPoller.Reaching(hold.Connected.Binding), Inbox, "a vendor's socket", async (unit, token) =>
                {
                    if (hold.Spent || !await InboundPoller.HeldAsync(unit, source, hold.Connected, token))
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

    /// <summary>
    /// The claim held for share in the credential's own transaction: a holder superseded or lapsed opens nothing. A held row's root
    /// held too, still bound as it was taken: one its holder left since (to the scope's, whose rows a holder reads too) opens nothing.
    /// </summary>
    private static async Task FenceAsync(IServiceProvider unit, SocketHold hold, CancellationToken ct)
    {
        if (hold.Connected.Binding.Holder is not null && !await InboundPoller.HeldAsync(unit, hold.Source, hold.Connected, ct))
        {
            throw new AttemptSuperseded(new InvalidOperationException($"{hold.Source.Name}'s connection {hold.Connection:D} changed since its holder took it."));
        }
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
        var (listed, rows) = await InboundPoller.Listing(dispatcher, source, Inbox, "a vendor's held sockets", async (unit, token) =>
        {
            var roots = await InboundPoller.Roots(unit, source, source.Options.Root!).ListAsync(source.Name, source.Options.Root!, token);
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
