using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A subject's memberships ended in the running write's transaction, every partition's and parent's, for an account's ending
/// (<see cref="ICallerAccount"/>): what judges that the caller is the person ending their own is the port's.
/// </summary>
internal static class SubjectEndings
{
    /// <summary>Whether the schema ends a subject's memberships and the runtime role may: false for an installation or grants from before.</summary>
    public static Task<bool> InstalledAsync(DbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select coalesce(has_function_privilege(to_regprocedure('{LeveeSchema.AccountEndingFunctions(db.LeveeSchemaName())[0]}'), 'execute'), false) as \"Value\""))
            .SingleAsync(ct);

    /// <summary>
    /// The transaction's subject's memberships ended, each place it held <paramref name="top"/> judged as the write commits
    /// (<see cref="LeveeErrors.LastOwner"/>), and its record written, which refuses every membership of it made after.
    /// </summary>
    public static Task EndAsync(DbContext db, string? top, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {db.LeveeSchemaName()}.levee_subject_end({{0}})", (object?)top ?? DBNull.Value), ct);

    /// <summary><paramref name="step"/> run once the running write's COMMIT is confirmed (<see cref="PostgresUnitOfWork.AfterCommit"/>).</summary>
    public static void AfterCommit(DbContext db, Func<CancellationToken, Task> step) =>
        ((PostgresUnitOfWork)(Aggregates.SealingOf(db) ?? throw new InvalidOperationException("No unit of work holds the context: end the account in a write's handler.")).Work)
            .AfterCommit(step);
}
