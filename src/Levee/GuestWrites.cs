namespace Levee;

/// <summary>
/// Whether a guest may still write: its sign-in's provider's say (Levee.Identity's), asked once a guest's write holds its turn
/// against the guest's move, so a write the move began after is refused before it commits.
/// </summary>
internal interface IGuestWrites
{
    /// <summary>True while <paramref name="guest"/> is still a guest and no move of its work has begun.</summary>
    Task<bool> HoldsAsync(string guest, CancellationToken ct);
}

/// <summary>How a transaction holds its turn against a guest's move (<see cref="IUnitOfWork.HoldGuestAsync"/>).</summary>
internal enum GuestHold
{
    /// <summary>A guest's own write: shared, the move waiting for it.</summary>
    Write,

    /// <summary>
    /// A guest's write sent from inside a call that holds the guest's turn: shared, beside that one rather than behind a move
    /// already waiting on it, and holding the move until it ends however long it outlives its sender.
    /// </summary>
    Sent,

    /// <summary>The move: exclusive, after every write that holds a turn, sent ones included.</summary>
    Move,
}

/// <summary>A call's turn against its guest's move, open while its transaction is: what a write it sends goes in.</summary>
internal sealed class GuestTurn(string guest)
{
    private volatile bool _open = true;

    public string Guest => guest;

    public bool Open => _open;

    public void Close() => _open = false;
}
