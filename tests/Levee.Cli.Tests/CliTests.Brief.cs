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
    public async Task The_brief_in_an_app_indexes_its_own_needs_beside_Levees_and_prints_each_entry_by_its_rows_command()
    {
        App(("Host", Sample));

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var lines = output.Split('\n');
        // Declared in Sample.Contracts, which the Host's assembly (Sample.Application's build) references.
        Assert.Contains("A need's entry: `dotnet levee brief --no-build --need <name>`, its name as its row begins.", lines);
        Assert.Contains("- a-note-a-member-keeps → `CreateNote` sent as the member", lines);
        var (fetched, entry, fetchError) = await Run(_dir, "brief", "--no-build", "--need", "a-note-a-member-keeps");
        Assert.Equal((0, ""), (fetched, fetchError));
        Assert.EndsWith("""

            ## A note a member keeps

            - `CreateNote` (Sample.Contracts): Send CreateNote(id, tenant, text) as the member, its id picked once per note, so a retry conflicts. (`docs/notes.md#Keeping a note`)

            """, entry, StringComparison.Ordinal);
        // The app's shape naming Levee's need is in Levee's entry, by Levee's name for it.
        const string Name = "a-costly-read-asked-again-a-dashboard-a-price-list-a-report";
        var row = Assert.Single(lines, l => l.StartsWith($"- {Name} → ", StringComparison.Ordinal));
        Assert.Contains("`CountNotes` sent as the member; `[Cached(Seconds = n)]` on the read's operation", row, StringComparison.Ordinal);
        var (_, shared, _) = await Run(_dir, "brief", "--no-build", "--need", Name);
        Assert.Contains("\n- `[Cached]`: ", shared, StringComparison.Ordinal);
        Assert.Contains("\n- `CountNotes` (Sample.Contracts): Send CountNotes(tenant) as the member: kept five minutes at most, until a write in the tenant commits; never counted again by a handler of your own. (`Sample.Contracts/Notes.cs`)\n", shared, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_index_command_runs_as_printed_its_Host_quoted_and_a_need_not_found_names_the_command_that_lists_them()
    {
        var host = StandIn("Ada's Host", build: Sample);

        var (code, output, _) = await Run(_dir, "brief", host, "--no-build");

        Assert.Equal(0, code);
        Assert.Contains("\n- a-note-a-member-keeps → ", output, StringComparison.Ordinal);
        var said = Assert.Single(output.Split('\n'), l => l.StartsWith("A need's entry: `", StringComparison.Ordinal));
        var printed = said["A need's entry: `".Length..said.IndexOf('`', "A need's entry: `".Length)].Replace("<name>", "a-note-a-member-keeps", StringComparison.Ordinal);
        Assert.Equal($"dotnet levee brief {Shell.Quote(host)} --no-build --need a-note-a-member-keeps", printed);
        var words = Words(printed);
        Assert.Equal(["dotnet", "levee", "brief", host, "--no-build", "--need", "a-note-a-member-keeps"], words);
        var (fetched, entry, _) = await Run(_dir, [.. words.Skip(2)]);
        Assert.Equal(0, fetched);
        Assert.Contains("\n- `CreateNote` (Sample.Contracts): ", entry, StringComparison.Ordinal);
        var (missing, _, error) = await Run(_dir, "brief", host, "--no-build", "--need", "a-note");
        Assert.Equal(1, missing);
        Assert.Contains("Those whose name holds it: a-note-a-member-keeps.", error, StringComparison.Ordinal);
        Assert.Contains($"Fix: dotnet levee brief {Shell.Quote(host)} --no-build lists every need", error, StringComparison.Ordinal);
    }

    /// <summary>A command's words as the shell it was quoted for reads them.</summary>
    private static List<string> Words(string command)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c == '\'' && Shell.PowerShell && quoted && i + 1 < command.Length && command[i + 1] == '\'')
            {
                word.Append('\'');
                i++;
            }
            else if (c == '\'')
            {
                quoted = !quoted;
                any = true;
            }
            else if (c == '\\' && !quoted && !Shell.PowerShell)
            {
                word.Append(command[++i]);
            }
            else if (c == ' ' && !quoted)
            {
                if (any || word.Length > 0)
                {
                    words.Add(word.ToString());
                }
                word.Clear();
                any = false;
            }
            else
            {
                word.Append(c);
            }
        }
        words.Add(word.ToString());
        return words;
    }

    [Fact]
    public async Task Two_Hosts_building_with_one_module_list_its_shape_once_and_a_Host_that_doesnt_build_is_named_with_its_fix()
    {
        App(("Host", Sample), ("Admin", Sample), ("Broken", Path.Combine(_dir, "Broken", "bin", "Broken.dll")));

        var (code, output, error) = await Run(_dir, "brief", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var lines = output.Split('\n');
        Assert.Single(lines, l => l == "- a-note-a-member-keeps → `CreateNote` sent as the member");
        var (_, entry, _) = await Run(_dir, "brief", "--no-build", "--need", "a-note-a-member-keeps");
        Assert.Single(entry.Split('\n'), l => l.StartsWith("- `CreateNote` (Sample.Contracts): ", StringComparison.Ordinal));
        var broken = Path.Combine("Broken", "Broken.csproj");
        Assert.Contains($"{broken} didn't build, so the app's own shapes it builds with aren't listed. Fix: dotnet build \"{broken}\", and read the brief again.", lines);
        // Said above the index, where an agent reading only the brief's head sees it.
        Assert.True(Array.FindIndex(lines, l => l.StartsWith(broken, StringComparison.Ordinal)) < Array.IndexOf(lines, "## Index"));
        // And beside an entry, which may lack the shapes it didn't list.
        Assert.Contains($"{broken} didn't build, so the app's own shapes it builds with aren't listed.", entry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_brief_named_a_Host_reads_that_Host_alone_and_outside_an_app_lists_Levees_only()
    {
        App(("Broken", Path.Combine(_dir, "Broken", "bin", "Broken.dll")));
        var host = StandIn(build: Sample);

        var (named, namedOutput, _) = await Run(_dir, "brief", host, "--no-build");
        var (outside, outsideOutput, _) = await Run(Path.GetTempPath(), "brief");

        Assert.Equal(0, named);
        Assert.Contains($"A need's entry: `dotnet levee brief {Shell.Quote(host)} --no-build --need <name>`", namedOutput, StringComparison.Ordinal);
        Assert.Contains("\n- a-note-a-member-keeps → `CreateNote` sent as the member\n", namedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Broken", namedOutput, StringComparison.Ordinal);
        Assert.Equal(0, outside);
        Assert.DoesNotContain("a-note-a-member-keeps", outsideOutput, StringComparison.Ordinal);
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

        var (code, output, error) = await Run(_dir, "brief", "--no-build", "--need", "a-note-a-member-keeps");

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
