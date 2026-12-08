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

    public static readonly RunTimeCheck LongStepInCall = new(Area,
        "Long step {0}, calling {1}, was started where an operation's call runs (its handler, a check, or a task one left running), whose "
        + "transaction and connection it would hold for the whole run. Fix: call context.LongStepAsync from the process's own RunAsync, "
        + "never from what it sends.");

    public static readonly RunTimeCheck LongStepUnmarked = new(Area,
        "Long step {0} calls {1}, which isn't a port marked to run long, so it's resolved and run outside the unit of work its "
        + "adapter expects. Fix: mark it [Port(RunsLong = true)] if its calls run for minutes outside the platform; otherwise call it "
        + "from an operation's handler, which a step sends (context.StepAsync).");

    public static readonly RunTimeCheck LongStepMany = new(Area,
        "Long step {0} calls {1}, a set of adapters (Many), and a long step's adapter is one, resolved for it alone. Fix: a port of its "
        + "own for each adapter a long step runs, [Port(RunsLong = true)] without Many.");

    public static readonly RunTimeCheck LongStepRepository = new(Area,
        "Long step {0} calls {1}, a repository, whose aggregates are loaded and saved in an operation's unit of work, never outside one. "
        + "Fix: read or change them in an operation's handler, which a step sends (context.StepAsync).");

    public static readonly RunTimeCheck LongStepSecret = new(Area,
        "Long step {0}'s result {1} is a secret, and what a long step answers is kept for every later run, sealed or not, beside the "
        + "adapter a credential is opened into. Fix: answer a reference to it (its row's id), never the value.");

    public static readonly RunTimeCheck LongStepHanded = new(Area,
        "Long step {0}'s result carries the {1} of a credential handed in it, and what a long step answers is kept for every later run. "
        + "Fix: use the credential inside the handover's call, and answer what it did (an id, an outcome), never a value it was handed.");

    public static readonly RunTimeCheck PageStuck = new(Area,
        "Page {1} of {0} answered not done, with the cursor it was sent as its next: the walk would read the same page forever. "
        + "Fix: answer the cursor past the page's last root as Next, and Done once a page reads fewer roots than it asks for.");
}
