namespace Levee.Inbound;

/// <summary>A held socket's claim as its take answered it: the token its holder accepts under, and the cursor last committed under any.</summary>
internal sealed record SocketClaim(Guid Token, string? Cursor);

/// <summary>
/// One holder's term on a connection's socket, from its take to its release: the connection as it was read then, its claim,
/// and the cursor last committed under it. Its accepts run one at a time, in the order called, and the first that isn't
/// acknowledged spends it: past an envelope that may not be kept, a later one would move the cursor beyond it.
/// </summary>
internal sealed class SocketHold : IHeldSocket
{
    private readonly InboundSocketHolder _holder;

    internal SocketHold(InboundSocketHolder holder, InboundSource source, Guid connection, Connected connected, SocketClaim claim)
    {
        _holder = holder;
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
    public SemaphoreSlim Acknowledging { get; } = new(1, 1);

    private int _spent;

    /// <summary>Once spent, never held again: a release, or an accept that wasn't acknowledged, racing one that was, still ends it.</summary>
    public bool Spent => Volatile.Read(ref _spent) == 1;

    public void Spend() => Volatile.Write(ref _spent, 1);

    string IHeldSocket.Source => Source.Name;

    Task<SocketAnswer> IHeldSocket.AcceptAsync(string eventId, ReadOnlyMemory<byte> body, string? cursor, CancellationToken ct) =>
        _holder.AcceptAsync(this, eventId, body, cursor, ct);
}
