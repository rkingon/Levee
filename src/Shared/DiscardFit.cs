namespace Levee;

/// <summary>
/// Why an operation can't be a job's discard (LEVEE123): one definition, compiled into the generator and the catalog, so the
/// build and the catalog made from an assembly the build didn't judge refuse alike, in the same words.
/// </summary>
internal static class DiscardFit
{
    /// <summary>An operation's scope kind, as a job's is compared with its discard's.</summary>
    public static string ScopeKind(bool platform, bool callerScoped, bool unscoped) =>
        platform ? "Platform" : callerScoped ? "CallerScoped" : unscoped ? "Unscoped" : "IScopedOperation";

    /// <summary>
    /// Why the discard isn't fit for <paramref name="job"/>, joined; null when it is. <paramref name="declared"/> is what it
    /// declares on [Operation], null when it isn't an operation.
    /// </summary>
    public static string? Unfit(string job, string jobKind, (bool Internal, int Effects, bool IdempotencyNone, string Kind)? declared, bool discardsItself)
    {
        var why = new List<string>();
        if (declared is not { } own)
        {
            why.Add("isn't an operation");
        }
        else
        {
            if (!own.Internal)
            {
                why.Add("isn't Internal, so a client could send it");
            }
            if (own.Effects != 2)
            {
                why.Add($"declares {Effects(own.Effects)}, where it only writes in the platform");
            }
            if (own.IdempotencyNone)
            {
                why.Add("declares Idempotency.None");
            }
            if (own.Kind != jobKind)
            {
                why.Add($"is {own.Kind}, where {job} is {jobKind}");
            }
        }
        if (discardsItself)
        {
            why.Add("declares a discard of its own");
        }
        return why.Count == 0 ? null : string.Join(", and ", why);
    }

    private static string Effects(int effects) => effects == 0
        ? "Effects.None"
        : string.Join(" | ", new[] { (1, "Effects.Read"), (2, "Effects.Write"), (4, "Effects.External") }.Where(f => (effects & f.Item1) != 0).Select(f => f.Item2));
}
