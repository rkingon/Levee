namespace Levee.Http;

/// <summary>
/// One call of an <see cref="Acts.Once"/> action: its read of whether an earlier send landed, and its marker once claimed,
/// carried by its request through every send of the call, so a resend after a refused credential is under the same claim.
/// Its end is recorded once, as the call ends, from the last send's evidence at the wire.
/// </summary>
internal abstract class OnceRun
{
    private IOnceLedger? _ledger;
    private OperationContext? _call;
    private TimeSpan _lease;
    private TimeSpan _wait;
    private int _ended;

    /// <summary>The marker as this call holds it; null until it's claimed.</summary>
    public OnceHeld? Held { get; private set; }

    /// <summary>What the last send's wire said of it: what the marker ends as.</summary>
    public OnceState? Last { get; set; }

    /// <param name="wait">How long an attempt handed over may still reach the vendor: nothing is sent again under the marker before.</param>
    public void Open(IOnceLedger ledger, OperationContext call, OnceHeld held, TimeSpan lease, TimeSpan wait)
    {
        (_ledger, _call, Held, _lease, _wait) = (ledger, call, held, lease, wait);
    }

    /// <summary>The claim held as an attempt is handed to the transport: false once it's lost, and nothing may be handed over.</summary>
    public async Task<bool> HandAsync(CancellationToken ct) => Held is { } held && await _ledger!.HandAsync(held, _lease, _wait, _call!, ct);

    /// <summary>The marker's end, once, as the call ends: unsent where no send said otherwise.</summary>
    public async Task EndAsync()
    {
        if (Held is { } held && Interlocked.Exchange(ref _ended, 1) == 0)
        {
            await _ledger!.EndAsync(held.Id, held.Claim, Last ?? OnceState.Unsent, _call!);
        }
    }
}

/// <summary>An <see cref="Acts.Once"/> call whose read answers what the action answers, <typeparamref name="T"/>.</summary>
/// <param name="nothing">What a landed marker answers where the read can't tell: an action that answers nothing has nothing the read must find. Null where it answers something.</param>
internal sealed class OnceRun<T>(Func<CancellationToken, Task<Result<Landing<T>>>> landed, Func<T>? nothing) : OnceRun
{
    public OnceRun(Func<CancellationToken, Task<Result<Landing<T>>>> landed)
        : this(landed, typeof(T) == typeof(Unit) ? () => (T)(object)Unit.Value : null)
    {
    }

    public Func<CancellationToken, Task<Result<Landing<T>>>> Landed { get; } = landed;

    public Func<T>? Nothing { get; } = nothing;
}

/// <summary>An attempt of an <see cref="Acts.Once"/> action whose claim was lost before it was handed to the transport: nothing of it was.</summary>
internal sealed class OnceClaimLostException() : Exception("The once marker's claim was lost before the attempt was handed to the transport.");
