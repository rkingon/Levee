namespace Levee;

/// <summary>
/// What may run as a job: one definition, compiled into the jobs Levee enqueues and into the catalog's diff, so a job the
/// diff says a change strands is one that could have been queued.
/// </summary>
internal static class Queued
{
    /// <summary>Why <paramref name="name"/> can't run as a job, by what it declares, or null.</summary>
    public static string? Refusal(string name, Idempotency idempotency, bool streams) =>
        streams ? $"{name} streams, and a job runs an operation that answers once. Enqueue an operation that does the work instead."
        : idempotency == Idempotency.None ? $"{name} can't run as a job: jobs run at least once, and it declares that repeating it isn't safe (Idempotency.None)."
        : null;
}
