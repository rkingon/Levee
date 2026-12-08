namespace Levee;

/// <summary>
/// The Postgres image an app names for development, read by <c>dotnet levee dev</c> from each Host's evaluation and by
/// Levee.Testing from its Test project's: one property, so development and the app's tests run one database.
/// </summary>
internal static class DevPostgresImage
{
    /// <summary>Where the app names none.</summary>
    public const string Default = "postgres:17-alpine";

    /// <summary>The MSBuild property an app names it by, once, in its <c>Directory.Build.props</c>.</summary>
    public const string Property = "LeveeDevPostgresImage";

    /// <summary>The runtimeconfig option <c>Levee.targets</c> writes a Test project's <see cref="Property"/> to.</summary>
    public const string Switch = "Levee.DevPostgresImage";

    /// <summary>What <paramref name="configured"/> (the switch, as <see cref="AppContext.GetData"/> reads it) names, else <see cref="Default"/>.</summary>
    public static string Of(object? configured) => configured is string named && !string.IsNullOrWhiteSpace(named) ? named.Trim() : Default;
}
