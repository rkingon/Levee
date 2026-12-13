using System.Text.Json;

namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Theory]
    [InlineData(new[] { "--json", "--mermaid" }, "--json and --mermaid are each the whole output. Fix: one of --json, --mermaid or --c4.")]
    [InlineData(new[] { "--mermaid", "--c4" }, "--mermaid and --c4 are each the whole output. Fix: one of --json, --mermaid or --c4.")]
    [InlineData(new[] { "--json", "--view", "data" }, "--json is the whole model, every view's facts in it. Fix: drop --view, or draw one: dotnet levee diagram --view <view>.")]
    [InlineData(new[] { "--c4", "--view", "data" }, "--c4 is one picture, of the containers. Fix: drop --view, or draw a view as a flowchart: dotnet levee diagram --view <view>.")]
    [InlineData(new[] { "--view", "tables" }, "There's no view tables. Fix: --view modules, --view roles, --view operations, --view data.")]
    public async Task Diagram_refuses_what_it_cant_print_before_it_builds_anything(string[] args, string refused)
    {
        var (code, output, error) = await Run(_dir, ["diagram", .. args]);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal(refused, error.TrimEnd());
    }

    [Fact]
    public async Task Diagram_prints_the_model_its_views_and_its_containers()
    {
        using var build = new Generated();
        var host = DiagramTests.App(build);

        var (jsonCode, json, _) = await Run(_dir, "diagram", host, "--json");
        var (modulesCode, modules, _) = await Run(_dir, "diagram", host);
        var (rolesCode, roles, _) = await Run(_dir, "diagram", host, "--view", "roles");
        var (c4Code, c4, _) = await Run(_dir, "diagram", host, "--c4");

        Assert.Equal([0, 0, 0, 0], [jsonCode, modulesCode, rolesCode, c4Code]);
        Assert.Equal(1, JsonDocument.Parse(json).RootElement.GetProperty("v").GetInt32());
        Assert.StartsWith("---\ntitle: \"Modules: ", modules, StringComparison.Ordinal);
        Assert.Contains("\nflowchart LR\n", modules, StringComparison.Ordinal);
        Assert.Contains("-->|implements| p0\n", modules, StringComparison.Ordinal);
        Assert.Contains("subgraph role_0[\"Host\"]", roles, StringComparison.Ordinal);
        Assert.StartsWith("C4Container\n", c4, StringComparison.Ordinal);
        // The Client is a library: it references the contracts, and runs as no container of its own.
        Assert.DoesNotContain("App.Client", c4, StringComparison.Ordinal);
    }
}
