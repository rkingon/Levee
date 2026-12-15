namespace Levee;

/// <summary>
/// The roles (<c>LeveeRole</c>) of tests and of what they share, by one predicate compiled into the analyzers and into
/// Levee.Http, so the build and a Host's run read a project's role alike: held to no code rule, and nothing that ships
/// carries them.
/// </summary>
internal static class TestRoles
{
    public static bool Includes(string role) => role is "UnitTest" or "PipelineTest" or "BrowserTest" or "TestSupport";
}
