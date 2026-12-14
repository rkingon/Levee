namespace Levee.EntityFrameworkCore;

/// <summary>What the store refuses about idempotency keys as the app runs: each a bug of the installation, thrown with its fix.</summary>
internal static class IdempotencyChecks
{
    public static readonly RunTimeCheck StepKeysNotInstalled = new("Postgres",
        "A process's step sent a write, and the schema {0} can't keep its key until the process's job completes: it lacks "
        + "levee_idempotency_complete(text, text, text, text), which 0.0.1-alpha.5 adds. Fix: run LeveeSchema.Upgrade as the owner "
        + "(migrationBuilder.UpgradeLeveeSchema()), then Levee's grants again.");

    public static readonly RunTimeCheck HeldKeysNotInstalled = new("Postgres",
        "{0} claimed an idempotency key holding {1}, and the schema {2} keeps no holder with its keys, so one holder's answer would be "
        + "replayed to another sending the same key. Fix: run LeveeSchema.Upgrade as the owner (migrationBuilder.UpgradeLeveeSchema()), "
        + "which keys each claim by its holder too (0.17.0).");
}
