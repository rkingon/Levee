namespace Levee;

/// <summary>
/// An effect outside the platform done once per key the app decides on (a message over SMTP, an SDK's own call): a marker
/// commits before it acts, in a transaction of its own, so a run after a crash, a rollback or a lost answer finds it and
/// acts again only once a read says it never landed. <see cref="OnceAsync"/> from the handler of an operation declaring
/// <see cref="Effects.External"/>; <see cref="PendingAsync"/> and <see cref="SettleAsync"/> are an operator's, from a
/// <see cref="OperationAttribute.Platform"/> operation.
/// </summary>
[Brief("A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)",
    Shape = "OnceAsync(\"<effect>\", operation.SendId, act, landed, ct) in an External handler, outside Levee.Http.",
    Doc = "docs/jobs.md#An effect done once")]
public interface IExternalEffects
{
    /// <summary>
    /// Runs <paramref name="act"/> once for <paramref name="key"/>: a marker of <paramref name="effect"/> under the key commits
    /// before it runs, and ends landed once it succeeds. A run that finds the marker landed answers success and runs nothing; one
    /// that finds it in flight (another run holds it) answers <see cref="LeveeErrors.EffectInFlight"/>; one that finds an
    /// earlier run may have acted runs <paramref name="landed"/>, acting again only when it answers
    /// <see cref="Landing{T}.Absent"/>, and answers <see cref="LeveeErrors.EffectMayHaveActed"/> when it answers
    /// <see cref="Landing{T}.Unknown"/> or there's none. A failure <paramref name="act"/> answers leaves the marker pending, as
    /// it may have acted. <paramref name="act"/> runs under a token cancelled at its lease, five minutes.
    /// </summary>
    /// <param name="effect">What it does, named by the app (<c>mail.welcome</c>): a key names one act of it.</param>
    /// <param name="key">The send id the operation that decided on it made, carried in the job's input.</param>
    /// <param name="act">What it does, once.</param>
    /// <param name="landed">A read of the outside: whether an earlier run's act landed, run with nothing else sent but reads.</param>
    /// <param name="ct">The caller's.</param>
    Task<Result<Unit>> OnceAsync(string effect, [SendId] string key, Func<CancellationToken, Task<Result<Unit>>> act,
        Func<CancellationToken, Task<Result<Landing<Unit>>>>? landed, CancellationToken ct);

    /// <summary>Every marker still pending, every scope's, oldest first: from a platform operation.</summary>
    Task<IReadOnlyList<PendingEffect>> PendingAsync(CancellationToken ct);

    /// <summary>
    /// Settles a pending marker no run holds, as the operator found it at the vendor: landed, so the next run does nothing, or
    /// not, so it acts. Written in the operation's own transaction, from a platform operation declaring
    /// <see cref="Effects.Write"/>: audited, and rolled back with it. False when no pending marker free of a run has that id.
    /// </summary>
    Task<bool> SettleAsync(Guid marker, bool landed, CancellationToken ct);
}

/// <summary>A pending marker: an effect that may have acted, and nothing has said whether.</summary>
/// <param name="Marker">Its id, which <see cref="IExternalEffects.SettleAsync"/> settles.</param>
/// <param name="Scope">The scope it was made in: a tenant's key, <c>""</c> for an unscoped operation's, null for a platform's.</param>
/// <param name="Effect">What it does: the app's name for it, or <c>&lt;provider&gt; &lt;action&gt;</c> for an <c>Acts.Once</c> action.</param>
/// <param name="Key">The key it was done under.</param>
/// <param name="Since">When it was first made.</param>
public sealed record PendingEffect(Guid Marker, string? Scope, string Effect, string Key, DateTimeOffset Since);

/// <summary>
/// What a read of the outside found of an effect sent before under its key: it landed, with what it made
/// (<see cref="Landing.Of{T}"/>); the vendor never acted on it (<see cref="Absent"/>), which a read says only where the vendor
/// documents it as authoritative; or it can't tell (<see cref="Unknown"/>), which leaves it to a discard or an operator.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "Absent and Unknown are the landing's own answers, as Result<T>'s factories are.")]
public sealed class Landing<T>
{
    private readonly T? _value;

    internal Landing(LandingKind kind, T? value)
    {
        Kind = kind;
        _value = value;
    }

    /// <summary>The vendor never acted on it: sent again.</summary>
    public static Landing<T> Absent { get; } = new(LandingKind.Absent, default);

    /// <summary>The read can't tell: nothing is sent again.</summary>
    public static Landing<T> Unknown { get; } = new(LandingKind.Unknown, default);

    internal LandingKind Kind { get; }

    internal T Value => Kind == LandingKind.Landed ? _value! : throw new InvalidOperationException("Only a landing that landed has a value.");
}

public static class Landing
{
    /// <summary>It landed, and made <paramref name="value"/>: <c>Unit.Value</c> where it answers nothing.</summary>
    public static Landing<T> Of<T>(T value)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(LandingKind.Landed, value);
    }
}

internal enum LandingKind
{
    Landed,
    Absent,
    Unknown,
}

/// <summary>
/// A probe running: what it sends is held to reads, since it's asking what an earlier send did, never doing it again.
/// Carried down the probe's own flow alone.
/// </summary>
internal static class Reconciling
{
    private static readonly AsyncLocal<bool> Running = new();

    public static bool Active => Running.Value;

    /// <summary>Runs <paramref name="probe"/> as a reconciliation, and what ran before it as it was after.</summary>
    public static async Task<Result<Landing<T>>> RunAsync<T>(Func<CancellationToken, Task<Result<Landing<T>>>> probe, CancellationToken ct)
    {
        Running.Value = true;
        try
        {
            return await probe(ct);
        }
        finally
        {
            Running.Value = false;
        }
    }
}

/// <summary>
/// The once markers (<c>levee_once</c>), each written in a transaction of its own beside the operation's, so its rollback
/// never takes one: Levee.EntityFrameworkCore's, registered by <c>AddLeveePostgres</c>, or Levee.Testing's, in memory, for a
/// test of an adapter alone.
/// </summary>
internal interface IOnceLedger
{
    /// <summary>The marker made and claimed, or how it was found; nothing is claimed unless it says so.</summary>
    Task<OnceClaim> ClaimAsync(OnceStart start, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The claim still held, as something of it is handed over: stamped, and its lease held to at least <paramref name="lease"/>
    /// from now. False when it was lost, and nothing may be handed over. Whatever ends the claim, no reclaim sends again before
    /// <paramref name="wait"/> from now: what was handed over may reach the vendor until then.
    /// </summary>
    Task<bool> HandAsync(OnceHeld held, TimeSpan lease, TimeSpan wait, OperationContext call, CancellationToken ct);

    /// <summary>
    /// A claim of a marker found <see cref="OnceFound.Reconcile"/>, taken once a read said it's absent: held only if nothing
    /// changed it since it was found and every hand-off's wait has passed. Null otherwise.
    /// </summary>
    Task<OnceHeld?> ReclaimAsync(OnceClaim found, TimeSpan lease, OperationContext call, CancellationToken ct);

    /// <summary>
    /// The marker's end, under its claim: landed, unsent, or pending once more with its claim let go. With no claim, a marker found
    /// to reconcile ends landed. Never throws: an end lost leaves the marker pending, for a later run's read.
    /// </summary>
    Task EndAsync(Guid marker, Guid? claim, OnceState state, OperationContext call);

    /// <summary>Every pending marker the operation's own transaction reads.</summary>
    Task<IReadOnlyList<PendingEffect>> PendingAsync(OperationContext call, CancellationToken ct);

    /// <summary>A pending marker no claim holds, settled in the operation's own transaction: false when there's none by that id.</summary>
    Task<bool> SettleAsync(Guid marker, bool landed, OperationContext call, CancellationToken ct);
}

/// <summary>
/// A provider's actions done once (<c>Acts.Once</c>), registered by Levee.Http as its typed client is: what the database's start
/// check knows needs the markers, before the first one is sent.
/// </summary>
internal sealed record OnceActions(string Provider, IReadOnlyList<string> Actions);

/// <summary>A marker to claim: what it does under which key, the connection and endpoint it's done with, and how long the claim holds before a later run may take it for abandoned.</summary>
internal sealed record OnceStart(string Effect, string Key, string? Connection, string? Origin, TimeSpan Lease);

/// <summary>
/// How a marker was found: claimed (made, or taken over where nothing was handed), landed, in flight, or to reconcile (a run
/// handed something over and holds it no longer). <paramref name="Turn"/> is its version as found, which a reclaim holds to.
/// </summary>
internal sealed record OnceClaim(OnceFound Found, Guid Id, Guid? Claim, long Turn, string? Connection, string? Origin)
{
    /// <summary>Whether it was made with another connection or endpoint than <paramref name="connection"/> and <paramref name="origin"/>.</summary>
    public bool Moved(string? connection, string? origin) =>
        !string.Equals(Connection, connection, StringComparison.Ordinal) || !string.Equals(Origin, origin, StringComparison.Ordinal);
}

internal enum OnceFound
{
    Claimed,
    Landed,
    InFlight,
    Reconcile,
}

/// <summary>A marker as its run holds it: its id and its claim.</summary>
internal sealed record OnceHeld(Guid Id, Guid Claim);

internal enum OnceState
{
    Pending,
    Landed,
    Unsent,
}

/// <summary>What a marker's run answers itself, before or instead of acting.</summary>
internal static class OnceAnswers
{
    public static Error InFlight(string effect) =>
        Error.Unavailable(LeveeErrors.EffectInFlight, $"{effect} is being done under its key by another run, which holds it: try again once that one has ended.");

    public static Error MayHaveActed(string effect, string why) =>
        Error.Conflict(LeveeErrors.EffectMayHaveActed, $"{effect} may have acted under its key already, and {why}: it isn't done again. "
            + "Its job's discard records it; an operator settles it once the vendor's side says (IExternalEffects.SettleAsync).");

    public static Error Moved(string effect) => MayHaveActed(effect, "its marker was made with another connection or endpoint, which a read of this one can't speak for");
}

/// <summary>An effect done once, held to where it's done from: refused before anything is marked or done.</summary>
internal static class EffectChecks
{
    public static readonly RunTimeCheck OutsideExternal = new("Jobs",
        "IExternalEffects.OnceAsync({0}) {1}: an effect outside the platform is declared in the catalog. "
        + "Fix: call it from the handler of an operation declared [Operation(..., Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)].");

    public static readonly RunTimeCheck FromDiscard = new("Jobs",
        "IExternalEffects.OnceAsync({0}) was called from a job's discard ({1}): a discard records what became of its job, and what it does is its own "
        + "unit's. Fix: do nothing outside the platform from a discard; what must be done is a job of its own the discard's handler enqueues.");

    public static readonly RunTimeCheck WhileReconciling = new("Jobs",
        "{0} was sent while a once marker's read ran (its landed callback): the read asks what an earlier send did, so it may only read. "
        + "Fix: read in the landed callback with Acts.Reads actions alone, and answer Landing.Of(<yourValue>), Landing<<YourRecord>>.Absent or Landing<<YourRecord>>.Unknown.");

    public static readonly RunTimeCheck Unrecordable = new("Jobs",
        "{0} is done once, and was done from {1}'s handler where nothing keeps its marker: Levee.EntityFrameworkCore isn't composed. "
        + "Fix: compose the app's database with AddLeveePostgres<TContext>(), which keeps each marker; a test of an adapter alone registers "
        + "services.AddLeveeOnceRecorder() (Levee.Testing).");

    public static readonly RunTimeCheck AtParentLevel = new("Jobs",
        "{0} is done once, and was done from {1}, which runs at its caller's parent's level: a marker is kept under a partition's scope, and this has none. "
        + "Fix: do it from the partition's write the route hands the work to.");

    public static readonly RunTimeCheck SettledOutsidePlatform = new("Jobs",
        "IExternalEffects.{0} was called from {1}, {2}: a marker is settled by the platform's operator, in a write the audit records. "
        + "Fix: call it from an operator's operation declared [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]{3}.");
}

/// <summary>
/// <see cref="IExternalEffects"/> over the ledger the app composes: the marker claimed beside the operation, the act run under
/// its claim, its end recorded after.
/// </summary>
internal sealed class ExternalEffects(TimeProvider time, IOnceLedger? ledger = null) : IExternalEffects
{
    /// <summary>How long a run holds an effect's claim, and its act runs, before a later run may take it for abandoned.</summary>
    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    public async Task<Result<Unit>> OnceAsync(string effect, [SendId] string key, Func<CancellationToken, Task<Result<Unit>>> act,
        Func<CancellationToken, Task<Result<Landing<Unit>>>>? landed, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(effect);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(act);
        if (Reconciling.Active)
        {
            throw new InvalidOperationException(EffectChecks.WhileReconciling.Format($"IExternalEffects.OnceAsync({effect})"));
        }
        var call = AmbientOperation.Current as OperationContext;
        if (call is null || !call.Descriptor.Effects.HasFlag(Effects.External))
        {
            throw new InvalidOperationException(EffectChecks.OutsideExternal.Format(effect,
                call is null ? "was called outside any operation's handler" : $"was called from {call.Descriptor.Name}, which doesn't declare Effects.External"));
        }
        if (call.Discarding)
        {
            throw new InvalidOperationException(EffectChecks.FromDiscard.Format(effect, call.Descriptor.Name));
        }
        if (call.Scope.Parent is not null)
        {
            throw new InvalidOperationException(EffectChecks.AtParentLevel.Format(effect, call.Descriptor.Name));
        }
        if (Past(call))
        {
            return Deadline(effect);
        }
        var once = ledger ?? throw new InvalidOperationException(EffectChecks.Unrecordable.Format(effect, call.Descriptor.Name));
        var found = await once.ClaimAsync(new OnceStart(effect, key, null, null, Lease), call, ct);
        OnceHeld? held;
        switch (found.Found)
        {
            case OnceFound.Landed:
                return Unit.Value;
            case OnceFound.InFlight:
                return OnceAnswers.InFlight(effect);
            case OnceFound.Reconcile:
                if (landed is null)
                {
                    return OnceAnswers.MayHaveActed(effect, "no read of the outside was given to say whether it landed");
                }
                var landing = await Reconciling.RunAsync(landed, ct);
                if (!landing.IsSuccess)
                {
                    return landing.Error;
                }
                switch (landing.Value.Kind)
                {
                    case LandingKind.Landed:
                        await once.EndAsync(found.Id, null, OnceState.Landed, call);
                        return Unit.Value;
                    case LandingKind.Unknown:
                        return OnceAnswers.MayHaveActed(effect, "its read couldn't tell whether it landed");
                }
                held = await once.ReclaimAsync(found, Lease, call, ct);
                if (held is null)
                {
                    return OnceAnswers.InFlight(effect);
                }
                break;
            default:
                held = new OnceHeld(found.Id, found.Claim!.Value);
                break;
        }
        return await ActAsync(once, held, effect, act, call, ct);
    }

    private async Task<Result<Unit>> ActAsync(IOnceLedger once, OnceHeld held, string effect, Func<CancellationToken, Task<Result<Unit>>> act,
        OperationContext call, CancellationToken ct)
    {
        if (Past(call))
        {
            await once.EndAsync(held.Id, held.Claim, OnceState.Unsent, call);
            return Deadline(effect);
        }
        // No wait: the act has returned before its marker ends, so nothing of it is left running to land later.
        if (!await once.HandAsync(held, Lease, TimeSpan.Zero, call, ct))
        {
            return OnceAnswers.InFlight(effect);
        }
        var state = OnceState.Pending;
        try
        {
            using var leased = CancellationTokenSource.CreateLinkedTokenSource(ct);
            leased.CancelAfter(Lease);
            var acted = await act(leased.Token);
            state = acted.IsSuccess ? OnceState.Landed : OnceState.Pending;
            return acted;
        }
        finally
        {
            await once.EndAsync(held.Id, held.Claim, state, call);
        }
    }

    private bool Past(OperationContext call) => call.Deadline is { } due && time.GetUtcNow() > due;

    private static Error Deadline(string effect) => Error.Conflict(LeveeErrors.JobDeadlinePassed, $"{effect} wasn't done: its job's deadline passed.");

    public async Task<IReadOnlyList<PendingEffect>> PendingAsync(CancellationToken ct)
    {
        var call = Operator(nameof(PendingAsync), write: false);
        return await Ledger(call).PendingAsync(call, ct);
    }

    public async Task<bool> SettleAsync(Guid marker, bool landed, CancellationToken ct)
    {
        var call = Operator(nameof(SettleAsync), write: true);
        return await Ledger(call).SettleAsync(marker, landed, call, ct);
    }

    private IOnceLedger Ledger(OperationContext call) =>
        ledger ?? throw new InvalidOperationException(EffectChecks.Unrecordable.Format("A marker", call.Descriptor.Name));

    /// <summary>The platform's operator: what any platform operation reads, and only its write settles.</summary>
    private static OperationContext Operator(string member, bool write)
    {
        var call = AmbientOperation.Current as OperationContext;
        var why = call is null ? "outside any operation's handler"
            : !call.Descriptor.Platform ? "which isn't a platform operation"
            : write && !call.Descriptor.Effects.HasFlag(Effects.Write) ? "which doesn't declare Effects.Write"
            : null;
        return why is null ? call! : throw new InvalidOperationException(EffectChecks.SettledOutsidePlatform.Format(member,
            call?.Descriptor.Name ?? "a check or a task of its own", why, write ? "" : ", or any platform operation for PendingAsync"));
    }
}
