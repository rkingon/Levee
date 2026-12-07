namespace Levee;

/// <summary>What a process's run refuses, as it runs: each a bug, thrown with its fix.</summary>
internal static class ProcessChecks
{
    private const string Area = "Jobs";

    public static readonly RunTimeCheck StepSecret = new(Area,
        "Step {0}'s result {1} is a secret, and a step's result is stored. Fix: return a reference to it, or seal them: "
        + "AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");

    public static readonly RunTimeCheck StepHeldNull = new(Area,
        "Step {0} answered null at {1}, which its result's type doesn't take there: what's recorded is what every later run reads, "
        + "and the catalog publishes it as taking none. Fix: answer a value there, or declare it nullable.");

    public static readonly RunTimeCheck StepNull = new(Area,
        "Step {0} answered null, which a step never does: its result is what every later run reads. Fix: answer a value (Unit.Value for a "
        + "step that only acts).");

    public static readonly RunTimeCheck StepSentTwice = new(Area,
        "Step {0} sent {1} twice with the same input in one run: a step's write is kept under a key made of what it is, so the "
        + "second would only be answered as the first, not done again. Fix: make each send's input name what it's for (carry the "
        + "item's id, the line it's about), or send the repeat from a step of its own.");

    public static readonly RunTimeCheck StepWriteSecretUnsealed = new(Area,
        "{0}, sent in step {1}, answers {2}, a secret, and a step's write is kept to answer its rerun, but this process's "
        + "results aren't sealed. Fix: answer a reference to the secret, not the secret; or seal them: "
        + "AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");

    public static readonly RunTimeCheck StepWriteSecretInputUnsealed = new(Area,
        "{0}, sent in step {1}, carries {2}, a secret, in its input, and a step's write is kept under a key made of what it is, but "
        + "this process isn't sealed, so the key would hold the secret's digest. Fix: seal it: AddLeveeJobs(sealSecrets: true) with "
        + "Oxbow's AddArgsEncryption(o => o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), whose key "
        + "hashes the write; or send the secret in a write of its own, outside the process.");

    public static readonly RunTimeCheck PageStuck = new(Area,
        "Page {1} of {0} answered not done, with the cursor it was sent as its next: the walk would read the same page forever. "
        + "Fix: answer the cursor past the page's last root as Next, and Done once a page reads fewer roots than it asks for.");
}
