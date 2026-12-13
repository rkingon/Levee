using System.Diagnostics;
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

    [Fact]
    public async Task Diagram_diff_prints_what_changed_between_two_models_as_markdown()
    {
        var model = DiagramTests.Model();
        File.WriteAllText(Path.Combine(_dir, "base.json"), ArchModelJson.Serialize(model));
        File.WriteAllText(Path.Combine(_dir, "head.json"), ArchModelJson.Serialize(model with { Operations = [] }));

        var (code, output, error) = await Run(_dir, "diagram", "diff", "base.json", "head.json");

        Assert.Equal((0, ""), (code, error));
        Assert.StartsWith("<!-- levee:diagram-diff -->\n### Architecture: `App.Host`\n\n`base.json` → `head.json`: 0 added, 1 removed, 0 changed.\n", output, StringComparison.Ordinal);
        Assert.Contains("- removed `notes.create` in `App.Contracts`\n", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json", "base.json isn't an architecture model: ")]
    [InlineData("{\"v\": 2}", "base.json isn't an architecture model this version of Levee")]
    [InlineData("{\"v\": 1}", "base.json isn't an architecture model: it isn't what v 1 writes, whole")]
    public async Task Diagram_diff_refuses_a_file_that_isnt_a_whole_v1_model(string text, string refused)
    {
        File.WriteAllText(Path.Combine(_dir, "base.json"), text);
        File.WriteAllText(Path.Combine(_dir, "head.json"), ArchModelJson.Serialize(DiagramTests.Model()));

        var (code, output, error) = await Run(_dir, "diagram", "diff", "base.json", "head.json");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith(refused, error, StringComparison.Ordinal);
        Assert.Contains("Fix: ", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"subscriptions\": []", "\"subscriptions\": [null]", "base.json isn't an architecture model: $.subscriptions[0] is null")]
    // Known to be none is a child's or parents' alone: a table's isolation is a policy or unknown.
    [InlineData("\"isolation\": {\n        \"known\": true,\n        \"source\": \"EnableScopeIsolation in 001_Notes\",\n        \"value\": {\n          \"kind\": \"scope\",\n          \"column\": \"Tenant\",\n          \"columnType\": \"text\"\n        }\n      }",
        "\"isolation\": {\"known\": true, \"source\": \"test\", \"value\": null}", "base.json isn't an architecture model: $.tables[0].isolation.value is null")]
    [InlineData("\"v\": 1,", "\"v\": 1, \"v\": 1,", "base.json isn't an architecture model: ")]
    public async Task Diagram_diff_refuses_what_v1_never_writes(string written, string instead, string refused)
    {
        var json = ArchModelJson.Serialize(DiagramTests.Model());
        Assert.Contains(written, json, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_dir, "base.json"), json.Replace(written, instead, StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(_dir, "head.json"), ArchModelJson.Serialize(DiagramTests.Model()));

        var (code, output, error) = await Run(_dir, "diagram", "diff", "base.json", "head.json");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith(refused, error, StringComparison.Ordinal);
        Assert.Contains("Fix: write it again: dotnet levee diagram --json.", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_diff_names_a_file_it_cant_read_and_how_to_write_it()
    {
        File.WriteAllText(Path.Combine(_dir, "head.json"), ArchModelJson.Serialize(DiagramTests.Model()));

        var (code, output, error) = await Run(_dir, "diagram", "diff", "base.json", "head.json");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith("base.json can't be read: ", error, StringComparison.Ordinal);
        Assert.Contains("Fix: write it: dotnet levee diagram --json > base.json", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("base.json")]
    [InlineData("base.json head.json --json")]
    public async Task Diagram_diff_takes_two_models_and_nothing_else(string given)
    {
        var (code, _, error) = await Run(_dir, ["diagram", "diff", .. given.Split(' ')]);

        Assert.Equal(1, code);
        Assert.StartsWith("diagram diff compares two models, and takes nothing else. Fix: dotnet levee diagram diff <BASE.json> <HEAD.json>", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "--json" }, "--json")]
    [InlineData(new[] { "--c4" }, "--c4")]
    [InlineData(new[] { "--view", "data" }, "--view")]
    public async Task Diagram_diff_against_a_ref_is_the_whole_output_and_refused_beside_another_before_anything_runs(string[] other, string dropped)
    {
        var (code, output, error) = await Run(_dir, ["diagram", "--diff", "main", .. other]);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal($"--diff prints what changed since main, as markdown: no picture or model beside it. Fix: drop {dropped}.", error.TrimEnd());
    }

    [Fact]
    public async Task Diagram_diff_against_a_ref_git_doesnt_know_is_refused_before_anything_is_built()
    {
        var repo = Path.Combine(_dir, "repo");
        Directory.CreateDirectory(repo);
        // Never built: were the ref checked after the build, this project's missing SDK reference would fail it first.
        File.WriteAllText(Path.Combine(repo, "App.Host.csproj"), "<Project><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup></Project>");
        await Git(repo, "init", "--quiet");
        await Git(repo, "add", ".");
        await Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--quiet", "-m", "base");

        var (code, output, error) = await Run(_dir, "diagram", Path.Combine(repo, "App.Host.csproj"), "--diff", "no-such-ref");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith("git doesn't know no-such-ref here. Fix: fetch it (git fetch origin no-such-ref)", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagram_diff_against_a_ref_needs_a_project_to_build_there()
    {
        var assembly = Path.Combine(_dir, "App.Host.dll");
        File.WriteAllText(assembly, "");

        var (code, _, error) = await Run(_dir, "diagram", assembly, "--diff", "main");

        Assert.Equal(1, code);
        Assert.StartsWith("--diff builds the Host as it was at main, so it needs the Host's project, not a build.", error, StringComparison.Ordinal);
    }

    internal static async Task<string> Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        var (code, output) = await Processes.RunAsync(start, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(code == 0, $"git {string.Join(' ', args)} failed: {output}");
        return output;
    }
}
