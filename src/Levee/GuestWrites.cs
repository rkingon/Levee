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

/// <summary>
/// A call's turn against its guest's move, held by its transaction: a guest's write sent from inside the call goes in it, with no
/// lock of its own, and the call ends (commits or rolls back, releasing the lock) only once every write in it has ended, so none
/// outlives the turn it went in.
/// </summary>
internal sealed class GuestTurn(string guest)
{
    private readonly Lock _lock = new();
    private int _inside;
    private bool _closed;
    private TaskCompletionSource? _drained;

    public string Guest => guest;

    /// <summary>A write sent from inside the call goes in its turn: false once the call is ending, when it takes a turn of its own.</summary>
    public bool TryEnter()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }
            _inside++;
            return true;
        }
    }

    /// <summary>A write that went in the turn has ended.</summary>
    public void Exit()
    {
        TaskCompletionSource? drained = null;
        lock (_lock)
        {
            if (--_inside == 0)
            {
                drained = _drained;
            }
        }
        drained?.TrySetResult();
    }

    /// <summary>No write goes in it from now, once every write that went in it has ended.</summary>
    public Task CloseAsync()
    {
        lock (_lock)
        {
            _closed = true;
            return _inside == 0 ? Task.CompletedTask : (_drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    /// <summary>The call's end of the turn, before its transaction's: its own turn closed, then its place in its sender's given up.</summary>
    public sealed class Ending(GuestTurn? own, GuestTurn? entered) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            if (own is not null)
            {
                await own.CloseAsync();
            }
            entered?.Exit();
        }
    }
}
