using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Inbound;

/// <summary>A connection's held socket as the inbox keeps its claim: which, when it was taken, and until when it's live.</summary>
internal sealed record SocketHolder(string Namespace, string Connection, Guid? Claim, DateTimeOffset? TakenAt, DateTimeOffset? ClaimedUntil)
{
    /// <summary>Its row's version as it was read: what a sweep requires to be unchanged since it saw it.</summary>
    public string Version { get; init; } = "";
}


/// <summary>
/// The inbox's side of a vendor's socket held open by one holder at a time: a holder takes the connection's claim in a short
/// transaction holding its root, keeps it live, accepts each envelope under it in a transaction that holds the root and the
/// claim, and releases it at its end. A successor takes over the claim it was started for, once the accepts in flight under
/// it commit; from then the superseded holder's accepts keep nothing and are answered nothing it could acknowledge.
/// </summary>
internal sealed partial class InboundSocketHolder(IServiceScopeFactory scopes, Dispatcher dispatcher, IServiceProvider root, ILogger<InboundSocketHolder> log) : ISocketInbox
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    /// <summary>
    /// The connection's claim for a holder's <paramref name="term"/>, when no one holds it, or when the one held is
    /// <paramref name="over"/>, the claim a successor was started to take over; null otherwise, or when there's no such connection.
    /// </summary>
    public async Task<SocketHold?> TakeAsync(InboundSource source, Guid connection, Guid? over, TimeSpan lease, TimeSpan term, CancellationToken ct)
    {
        if (source.Options.Root is null)
        {
            throw new ArgumentException($"The inbound source {source.Name} connects from settings: a held socket's connection is a root's, whose row is held as each envelope is kept.",
                nameof(source));
        }
        var named = connection.ToString("D");
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        if (await source.ConnectAsync(services.ServiceProvider, dispatcher, named, source.Options.Root, accepting: false, keyed: false, ct) is not { } held)
        {
            return null;
        }
        InboundAcceptor.Fits(source, held.Caller, held.Binding);
        var claim = await dispatcher.InUnitAsync(InboundPoller.Reaching(held.Binding), Inbox, "a vendor's socket", async (unit, token) =>
        {
            if (!await InboundPoller.HeldAsync(unit, source, held, token))
            {
                return null;
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await inbox.SocketTakeAsync(source.Name, held.Binding.Namespace, named, over, lease, term, token);
        }, ct);
        return claim is null ? null : new SocketHold(source, connection, held, claim);
    }

    /// <summary>
    /// The hold's claim kept live another <paramref name="lease"/> while its root is still the connection it was taken as: false
    /// once it isn't (spent, taken over, lapsed, or its root gone, moved or given to another holder), when its holder ends.
    /// </summary>
    public Task<bool> RenewAsync(SocketHold hold, TimeSpan lease, CancellationToken ct) =>
        dispatcher.InUnitAsync(InboundPoller.Reaching(hold.Connected.Binding), Inbox, "a vendor's socket", async (unit, token) =>
        {
            if (hold.Spent || !await InboundPoller.HeldAsync(unit, hold.Source, hold.Connected, token))
            {
                return false;
            }
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await inbox.SocketRenewAsync(hold.Source.Name, hold.Namespace, hold.Claim, lease, token) is not null;
        }, ct);

    /// <summary>
    /// An envelope the socket brought, named by the vendor's id for it and read as the source's record, kept with
    /// <paramref name="cursor"/> (where a resume would start after it) when the vendor has one. Acknowledge it only when it's
    /// <see cref="SocketAnswer.Accepted"/> or <see cref="SocketAnswer.Duplicate"/>; any other answer ends the hold.
    /// </summary>
    public async Task<SocketAnswer> AcceptAsync(SocketHold hold, string eventId, ReadOnlyMemory<byte> body, string? cursor, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        var source = hold.Source;
        var (jobs, seal) = root.GetService<IInboundQueue>() is { Seal: { } sealing } queue
            ? (queue.Table, sealing)
            : throw new InvalidOperationException(InboundChecks.Unsealed.Format(source.Name));
        try
        {
            await hold.Gate.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Never kept, so no envelope after it may be: the next would move the cursor past it.
            hold.Spend();
            throw;
        }
        try
        {
            if (hold.Spent)
            {
                return SocketAnswer.Superseded;
            }
            var answer = SocketAnswer.Unavailable;
            try
            {
                answer = await KeepAsync(hold, jobs, seal, eventId, body, cursor, ct);
            }
            finally
            {
                // Thrown or cancelled too: whether it committed isn't known.
                if (answer is not (SocketAnswer.Accepted or SocketAnswer.Duplicate))
                {
                    hold.Spend();
                }
            }
            if (answer is SocketAnswer.Accepted or SocketAnswer.Duplicate && cursor is not null)
            {
                hold.Cursor = cursor;
            }
            Telemetry.Delivery(source.Name, answer.ToString().ToLowerInvariant(), log);
            return answer;
        }
        finally
        {
            hold.Gate.Release();
        }
    }

    private async Task<SocketAnswer> KeepAsync(SocketHold hold, string jobs, ResultSeal seal, string eventId, ReadOnlyMemory<byte> body, string? cursor, CancellationToken ct)
    {
        var source = hold.Source;
        try
        {
            var payload = InboxEntry.Payload(seal, body.Span);
            var (answer, reopened) = await dispatcher.InUnitAsync(InboundPoller.Reaching(hold.Connected.Binding), Inbox, "a vendor's socket", async (unit, token) =>
            {
                if (!await InboundPoller.HeldAsync(unit, source, hold.Connected, token))
                {
                    return (SocketAnswer.Changed, false);
                }
                var inbox = unit.GetRequiredService<IInbox>();
                await inbox.OwnAsync(token);
                var (held, duplicate, reopened) = await inbox.SocketAcceptAsync(jobs, source.Name, hold.Connected.Binding, hold.Claim, hold.Cursor, cursor,
                    Guid.CreateVersion7(), eventId, payload, hold.Connection.ToString("D"), hold.Connected.Caller.Subject, source.Options.Queue, source.Options.MaxAttempts,
                    token);
                return (!held ? SocketAnswer.Superseded : duplicate ? SocketAnswer.Duplicate : SocketAnswer.Accepted, reopened);
            }, ct);
            if (reopened)
            {
                InboundLogs.Reopened(log, source.Name, eventId);
            }
            return answer;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogAcceptFailed(log, e, source.Name);
            return SocketAnswer.Unavailable;
        }
    }

    /// <summary>The hold's end with no successor: its claim given up, so the next holder needn't wait for it to lapse. Best effort.</summary>
    public async Task ReleaseAsync(SocketHold hold, CancellationToken ct)
    {
        hold.Spend();
        try
        {
            await OwnAsync(async (inbox, token) =>
            {
                await inbox.SocketReleaseAsync(hold.Source.Name, hold.Namespace, hold.Claim, token);
                return true;
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogReleaseFailed(log, e, hold.Source.Name);
        }
    }

    /// <summary>Each of the source's held sockets, for whatever starts their holders and hands one over.</summary>
    public Task<IReadOnlyList<SocketHolder>> HoldersAsync(InboundSource source, CancellationToken ct) =>
        OwnAsync((inbox, token) => inbox.SocketHoldersAsync(source.Name, token), ct);

    private Task<T> OwnAsync<T>(Func<IInbox, CancellationToken, Task<T>> run, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's socket", async (unit, token) =>
        {
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await run(inbox, token);
        }, ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s envelope couldn't be kept; it isn't acknowledged, and its holder ends")]
    private static partial void LogAcceptFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s held socket couldn't release its claim; the next holder takes it once it lapses")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, string source);
}
