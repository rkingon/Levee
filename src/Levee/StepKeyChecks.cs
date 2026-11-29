namespace Levee;

/// <summary>What a process's step refuses as it sends a write under its key: each a bug, thrown with its fix.</summary>
internal static class StepKeyChecks
{
    private const string Area = "Jobs";

    public static readonly RunTimeCheck SentTwice = new(Area,
        "Step {0} sent {1} twice with the same input in one run: a step's write is kept under a key made of what it is, so the "
        + "second would only be answered as the first, not done again. Fix: make each send's input name what it's for (carry the "
        + "item's id, the line it's about), or send the repeat from a step of its own.");

    public static readonly RunTimeCheck SecretUnsealed = new(Area,
        "{0}, sent in step {1}, answers {2}, a secret, and a step's write is kept to answer its rerun, but this process's "
        + "results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: "
        + "AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");
}
