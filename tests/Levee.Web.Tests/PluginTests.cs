namespace Levee.Web.Tests;

/// <summary>Levee's Vite plugin and its rules, tested by Node's own runner (src/Levee.Web/ui/test), run here so CI runs them.</summary>
public sealed class PluginTests
{
    [Fact]
    public async Task The_plugins_own_tests_pass()
    {
        if (NodeRun.Missing is { } why)
        {
            Assert.Skip($"Levee's Vite plugin is tested with Node.js: {why}.");
        }
        var ui = Repo.Path("src", "Levee.Web", "ui");
        var ct = TestContext.Current.CancellationToken;
        if (!Directory.Exists(Path.Combine(ui, "node_modules")))
        {
            var (installed, log) = await NodeRun.RunAsync("npm", ["ci", "--no-audit", "--no-fund"], ui, ct);
            Assert.True(installed == 0, log);
        }

        var (exit, output) = await NodeRun.RunAsync("node", ["--test"], ui, ct);

        Assert.True(exit == 0, output);
    }
}
