using Oxbow;

namespace Levee;

/// <summary>
/// Oxbow's tables and grants as Levee's owner runs them: one definition, compiled into <c>dotnet levee db</c> and into
/// Levee.Testing, so a test's database is granted what the printed grants give.
/// </summary>
internal static class OxbowSql
{
    public static string Sql { get; } = string.Join("\n", OxbowSchema.GetMigrations(0).Select(m => $"-- Oxbow schema version {m.Version}\n{m.Sql}"));

    // Only the owner migrates, whatever a release of Oxbow grants on its migration table.
    public static string Grants(string role) => OxbowSchema.GetGrants(role) + $"\nrevoke insert, update, delete on public.oxbow_migration from {role};";
}
