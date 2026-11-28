namespace Levee;

/// <summary>
/// What an operation's declaration says of how it's run again and what's kept of its answers: one definition, compiled into
/// the dispatcher and the catalog's diff, so a kept answer the diff says a change strands is one the platform keeps.
/// </summary>
internal static class Declared
{
    /// <summary>Nothing beyond reading: a read-only transaction holds it, and a key's retry of it just runs it again.</summary>
    public static bool ReadOnly(Effects effects) => (effects & ~Effects.Read) == Effects.None;

    /// <summary>For work that runs at least once (a job, a process's run): a repeat of its writes is held by its declaration alone.</summary>
    public static bool MayRunAgain(Effects effects, Idempotency idempotency) => ReadOnly(effects) || idempotency != Idempotency.None;

    /// <summary>
    /// A key keeps what a write answered once (a read's key is ignored), unless its result may carry a secret, which is never
    /// kept (<paramref name="replayable"/>).
    /// </summary>
    public static bool KeptByKey(Effects effects, bool streams, bool replayable) => !ReadOnly(effects) && !streams && replayable;

    /// <summary>A process's step records what an operation answered once, and a process sends only what may run again.</summary>
    public static bool KeptByStep(Effects effects, Idempotency idempotency, bool streams) => !streams && MayRunAgain(effects, idempotency);
}
