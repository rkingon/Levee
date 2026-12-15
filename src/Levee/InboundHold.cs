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
    Shape = "[Port(RunsLong = true)] IYourSocket : IInboundSocket; an [Adapter(TakesCredentials = true)] connects in handover.OpenAsync, each envelope to socket.AcceptAsync(eventId, body, cursor, ack, ct); o.HoldFrom<TRoot>(), o.HeldBy<IYourSocket>(term, queue). No hosted service; no ack before AcceptAsync.",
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
    private readonly IHeldSocket _hold;
    private readonly int _maxBytes;
    private readonly CancellationTokenSource _ending;
    private readonly ILogger _log;
    private int _ended;

    internal InboundSocket(IHeldSocket hold, int maxBytes, CancellationTokenSource ending, ILogger log)
    {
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
                InboundSocketLogs.Unkept(_log, _hold.Source, why);
                End(superseded: false);
                return false;
            }
            var answer = await _hold.AcceptAsync(eventId, body, cursor, ct);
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

/// <summary>What an envelope a socket brought was answered: the vendor is acknowledged only once it's accepted or a duplicate.</summary>
internal enum SocketAnswer
{
    /// <summary>Kept, with its processing job.</summary>
    Accepted,

    /// <summary>Kept already, whichever way it came first.</summary>
    Duplicate,

    /// <summary>Its hold holds no longer (taken over, lapsed, released, or spent by an earlier failure): nothing kept, and the holder ends.</summary>
    Superseded,

    /// <summary>Its connection's root changed (gone, moved, its caller, <c>where</c>) since it was taken: nothing kept, and the holder ends.</summary>
    Changed,

    /// <summary>The inbox couldn't keep it now: nothing kept that's known of, and the holder ends.</summary>
    Unavailable,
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

/// <summary>
/// A faked vendor in this Host (Levee.Testing's), which holds the supervisor of every held socket to what a test drives: a holder
/// on its own would take answers another test queued. Held while any is, unless a fake socket runs them in the background.
/// </summary>
internal sealed class InboundSocketsHeld(Func<bool> background)
{
    public bool Background => background();
}

internal static partial class InboundSocketLogs
{
    [LoggerMessage(Level = LogLevel.Error,
        Message = "{Source}'s socket brought an envelope with {Why}: it isn't kept or acknowledged, and its holder ends")]
    public static partial void Unkept(ILogger logger, string source, string why);
}
