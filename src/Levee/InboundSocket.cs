using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>A held socket's claim as its take answered it: the token its holder accepts under, and the cursor last committed under any.</summary>
internal sealed record SocketClaim(Guid Token, string? Cursor);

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

/// <summary>
/// One holder's term on a connection's socket, from its take to its release: the connection as it was read then, its claim,
/// and the cursor last committed under it. Its accepts run one at a time, in the order called, and the first that isn't
/// acknowledged spends it: past an envelope that may not be kept, a later one would move the cursor beyond it.
/// </summary>
internal sealed class SocketHold
{
    internal SocketHold(InboundSource source, Guid connection, Connected connected, SocketClaim claim)
    {
        Source = source;
        Connection = connection;
        Connected = connected;
        Claim = claim.Token;
        Cursor = claim.Cursor;
    }

    public InboundSource Source { get; }

    /// <summary>The root's key: the connection held.</summary>
    public Guid Connection { get; }

    /// <summary>The claim held: what a successor taking over names.</summary>
    public Guid Claim { get; }

    /// <summary>The cursor last committed under any claim on the connection, as this hold knows it: where a resume starts.</summary>
    public string? Cursor { get; internal set; }

    internal Connected Connected { get; }

    internal string Namespace => Connected.Binding.Namespace;

    internal SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Held across an envelope's accept and its acknowledgement: a second waits until the first is acknowledged.</summary>
    internal SemaphoreSlim Acknowledging { get; } = new(1, 1);

    private int _spent;

    /// <summary>Once spent, never held again: a release, or an accept that wasn't acknowledged, racing one that was, still ends it.</summary>
    internal bool Spent => Volatile.Read(ref _spent) == 1;

    internal void Spend() => Volatile.Write(ref _spent, 1);
}
