namespace Levee.EntityFrameworkCore;

/// <summary>What the start check refuses about jobs, where it reads the database.</summary>
internal static class JobsChecks
{
    public static readonly StartupCheck OxbowUnregistered = new("Jobs",
        "Oxbow's tables are installed but the app doesn't register Oxbow, which is what answers for them, so its role reaches a queue no one "
        + "holds: {0}. Fix: register it where the app composes, services.AddLeveeOxbow() (Levee.Oxbow), or drop Oxbow's tables if the app "
        + "runs no jobs; never isolate or share them.");
}
