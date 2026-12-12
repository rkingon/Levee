namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    /// <summary>An app of the Hosts named, each a stand-in whose build is the assembly given, listed by the app's solution.</summary>
    private void App(params (string Name, string Build)[] hosts)
    {
        foreach (var (name, build) in hosts)
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
            File.WriteAllText(Path.Combine(_dir, name, $"{name}.csproj"), $"""
                <Project>
                  <PropertyGroup><LeveeRole>Host</LeveeRole><TargetPath>{build}</TargetPath></PropertyGroup>
                  <Target Name="Restore" />
                  <Target Name="Build" />
                </Project>
                """);
        }
        File.WriteAllText(Path.Combine(_dir, "App.slnx"),
            $"<Solution>{string.Concat(hosts.Select(h => $"<Project Path=\"{h.Name}/{h.Name}.csproj\" />"))}</Solution>");
    }

    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "Sample.Application.dll");

    [Fact]
    public async Task The_brief_in_an_app_lists_its_own_shapes_from_the_assemblies_its_Host_builds_with_beside_Levees()
    {
        App(("Host", Sample));

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var lines = output.Split('\n');
        // Declared in Sample.Contracts, which the Host's assembly (Sample.Application's build) references.
        Assert.Contains("- A note a member keeps → `CreateNote` sent as the member", lines);
        var entry = output[output.IndexOf("\n### A note a member keeps\n", StringComparison.Ordinal)..];
        Assert.StartsWith("""

            ### A note a member keeps

            - `CreateNote` (Sample.Contracts): Send CreateNote(id, tenant, text) as the member, its id picked once per note, so a retry conflicts. (`docs/notes.md#Keeping a note`)

            """, entry, StringComparison.Ordinal);
        Assert.Contains("- `IStartCheck`: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_Hosts_building_with_one_module_list_its_shape_once_and_a_Host_that_doesnt_build_is_named_with_its_fix()
    {
        App(("Host", Sample), ("Admin", Sample), ("Broken", Path.Combine(_dir, "Broken", "bin", "Broken.dll")));

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var lines = output.Split('\n');
        Assert.Single(lines, l => l == "- A note a member keeps → `CreateNote` sent as the member");
        Assert.Single(lines, l => l.StartsWith("- `CreateNote` (Sample.Contracts): ", StringComparison.Ordinal));
        var broken = Path.Combine("Broken", "Broken.csproj");
        Assert.Contains($"{broken} didn't build, so the app's own shapes it builds with aren't listed. Fix: dotnet build \"{broken}\", and read the brief again.", lines);
        // Said above the index, where an agent reading only the brief's head sees it.
        Assert.True(Array.FindIndex(lines, l => l.StartsWith(broken, StringComparison.Ordinal)) < Array.IndexOf(lines, "## Index"));
    }

    [Fact]
    public async Task The_brief_named_a_Host_reads_that_Host_alone_and_outside_an_app_lists_Levees_only()
    {
        App(("Broken", Path.Combine(_dir, "Broken", "bin", "Broken.dll")));
        var host = StandIn(build: Sample);

        var (named, namedOutput, _) = await Run(_dir, "brief", host, "--no-build");
        var (outside, outsideOutput, _) = await Run(Path.GetTempPath(), "brief");

        Assert.Equal(0, named);
        Assert.Contains("- `CreateNote` (Sample.Contracts): ", namedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Broken", namedOutput, StringComparison.Ordinal);
        Assert.Equal(0, outside);
        Assert.DoesNotContain("(Sample.Contracts)", outsideOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_build_missing_what_it_references_is_named_and_the_other_Hosts_shapes_still_listed()
    {
        // Sample's own assemblies without Levee's beside them: what their attributes name can't be resolved.
        var partial = Directory.CreateDirectory(Path.Combine(_dir, "Partial", "bin")).FullName;
        foreach (var dll in new[] { "Sample.Application.dll", "Sample.Contracts.dll", "Sample.Domain.dll" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, dll), Path.Combine(partial, dll));
        }
        App(("Host", Sample), ("Partial", Path.Combine(partial, "Sample.Application.dll")));

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var lines = output.Split('\n');
        Assert.Single(lines, l => l.StartsWith("- `CreateNote` (Sample.Contracts): ", StringComparison.Ordinal));
        Assert.Single(lines, l => l.StartsWith($"The app's own shapes {Path.Combine("Partial", "Partial.csproj")} builds with aren't listed: ", StringComparison.Ordinal)
            && l.EndsWith($"Fix: dotnet build \"{Path.Combine("Partial", "Partial.csproj")}\", and read the brief again.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_app_whose_solution_cant_be_read_still_gets_Levees_brief_and_the_fix()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "App.slnx"), "<<<<<<< HEAD\n<Solution>", TestContext.Current.CancellationToken);

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("\n## Index\n", output, StringComparison.Ordinal);
        Assert.Contains("The app's own shapes aren't listed: App.slnx can't be read (", output, StringComparison.Ordinal);
    }
}
