namespace Levee.Testing;

/// <summary>What <see cref="LeveePostgres.StartAsync"/> refuses in its options, before the app's role connects.</summary>
internal static class TestingChecks
{
    private const string Area = "Testing";

    internal static readonly RunTimeCheck JobsWithoutTables = new(Area,
        "Jobs is set, but Oxbow's tables aren't there after Migrate. Fix: leave JobsSchema on, or install them in the app's migrations "
        + "(OxbowSchema.GetMigrations).");
}
