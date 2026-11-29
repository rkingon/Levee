namespace Levee;

/// <summary>What a process's run refuses, as it runs: each a bug, thrown with its fix.</summary>
internal static class ProcessChecks
{
    private const string Area = "Jobs";

    public static readonly RunTimeCheck StepSecret = new(Area,
        "Step {0}'s result {1} is a secret, and a step's result is stored. Fix: return a reference to it, or seal them: "
        + "AddLeveeJobs(sealSecrets: true) with Oxbow's AddArgsEncryption.");

    public static readonly RunTimeCheck StepNull = new(Area,
        "Step {0} answered null, which a step never does: its result is what every later run reads. Fix: answer a value (Unit.Value for a "
        + "step that only acts).");
}
