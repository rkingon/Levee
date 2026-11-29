namespace Levee;

/// <summary>What a process's step refuses as it sends a write under its key: each a bug, thrown with its fix.</summary>
internal static class StepKeyChecks
{
    private const string Area = "Jobs";

    public static readonly RunTimeCheck SentOtherwise = new(Area,
        "Step {0} sent {1} with other input than its first run did, in the step's send number {2} of {1}: a rerun matches each "
        + "write a step sends to its first run's by its operation and its number among the step's sends of it, and the first committed. "
        + "Fix: make what a step sends depend only on what's recorded (the process's input, earlier steps' results), never on a "
        + "read made in the step or a value made fresh (a new id, the time): read in a step of its own first, then send in the "
        + "next, one after another; or give the changed work a step of a new name, which runs it afresh.");

    public static readonly RunTimeCheck SecretUnsealed = new(Area,
        "{0}, sent in step {1}, answers {2}, a secret, and a step's write is kept to answer its rerun, but this process's "
        + "results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: "
        + "AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");
}
