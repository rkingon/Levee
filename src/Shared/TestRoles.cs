namespace Levee;

/// <summary>
/// The roles (<c>LeveeRole</c>) of tests and of what they share, by one predicate compiled into the analyzers, Levee.Http
/// and the tool, so the build, a Host's run and <c>dotnet levee dev</c>'s build read a project's role alike: held to no
/// code rule, nothing that ships carries them, and dev's build leaves them out.
/// </summary>
internal static class TestRoles
{
    public static bool Includes(string role) => role is "UnitTest" or "PipelineTest" or "BrowserTest" or "TestSupport";
}
