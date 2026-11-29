namespace Levee.EntityFrameworkCore;

/// <summary>What the store refuses about idempotency keys as the app runs: each a bug of the installation, thrown with its fix.</summary>
internal static class IdempotencyChecks
{
    public static readonly RunTimeCheck StepKeysNotInstalled = new("Postgres",
        "A process's step sent a write, and the schema {0} can't keep its key until the process's job completes: it lacks "
        + "levee_idempotency_complete(text, text, text, text), which 0.0.1-alpha.5 adds. Fix: run LeveeSchema.Upgrade as the owner "
        + "(migrationBuilder.UpgradeLeveeSchema()), then Levee's grants again.");
}
