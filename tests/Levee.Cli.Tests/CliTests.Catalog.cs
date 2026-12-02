using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public async Task Catalog_reads_every_operation_a_build_can_see()
    {
        var (code, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory);

        Assert.Equal(0, code);
        var create = output.Split('\n').Single(l => l.StartsWith("notes.create ", StringComparison.Ordinal));
        Assert.Matches(@"^notes\.create\s+member\s+write\s+conflicts\s+input\s+yes\s+Writes a note\.$", create.TrimEnd());
    }

    [Fact]
    public async Task Catalog_as_json()
    {
        var (_, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--json");

        // Under "operations": the Sample declares product events, so its catalog is the operations and the events.
        Assert.Contains("""
                {
                  "name": "notes.list",
                  "access": "member",
                  "effects": "read",
                  "idempotency": "safe",
                  "platform": false,
                  "scope": "input",
                  "internal": false,
                  "streams": false,
                  "handled": true,
                  "summary": "The tenant's notes, oldest first.",
                  "type": "Sample.Contracts.ListNotes",
                  "result": "list<Sample.Contracts.NoteView?>",
                  "replayable": true,
                  "errors": [],
                  "refusals": [],
            """.ReplaceLineEndings("\n"), output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_carries_each_operations_errors_and_its_contract_as_the_wire_holds_it()
    {
        var (_, output, _) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--json");

        var create = CatalogFile.Parse(output, "the catalog").Operations.Single(o => o.Name == "notes.create");
        Assert.Equal(["note.banned", "note.empty"], create.Errors);
        Assert.Equal("Sample.Contracts.NoteView", create.Result.ToString());
        Assert.Equal([new("id", TypeRef.Parse("Guid")), new("tenant", TypeRef.Parse("string")), new MemberShape("text", TypeRef.Parse("string"))],
            ((RecordShape)create.Types["Sample.Contracts.CreateNote"]).Members);
        Assert.Equal(["title"], ((RecordShape)create.Types["Sample.Contracts.NoteView"]).Retired);
    }

    /// <summary>A project whose build is the Sample beside these tests, for what reads a project's build with --no-build.</summary>
    private string StandIn(string name = "Host", string? build = null, string? assets = null)
    {
        Directory.CreateDirectory(Path.Combine(_dir, name));
        var project = Path.Combine(_dir, name, $"{name}.csproj");
        File.WriteAllText(project, $"""
            <Project>
              <PropertyGroup><TargetPath>{build ?? Path.Combine(AppContext.BaseDirectory, "Sample.Application.dll")}</TargetPath><ProjectAssetsFile>{assets}</ProjectAssetsFile></PropertyGroup>
              <Target Name="Restore" />
              <Target Name="Build" />
            </Project>
            """);
        return project;
    }

    /// <summary>The published catalog as it was before the build moved on: notes.edit not yet served, notes.create taking a priority since dropped.</summary>
    private static void Behind(string published)
    {
        var catalog = CatalogFile.Parse(File.ReadAllText(published), published);
        var views = catalog.Operations;
        var create = views.Single(o => o.Name == "notes.create");
        var input = (RecordShape)create.Types[create.Type];
        var dropped = create with
        {
            Types = new Dictionary<string, TypeShape>(create.Types) { [create.Type] = new RecordShape([.. input.Members, new("priority", TypeRef.Parse("int"), new WireValue("0"))]) },
        };
        File.WriteAllText(published, CatalogFile.Serialize(new([.. views.Where(o => o.Name != "notes.edit").Select(o => o.Name == "notes.create" ? dropped : o)],
            catalog.Events)));
    }

    [Fact]
    public async Task Catalog_publishes_beside_its_project_and_diff_holds_the_build_to_it()
    {
        var project = StandIn();
        var published = Path.Combine(_dir, "Host", "catalog.json");

        var (written, _, writeError) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal((0, ""), (written, writeError));
        Assert.Equal((await Run(_dir, "catalog", project, "--no-build", "--json")).Output, await File.ReadAllTextAsync(published, TestContext.Current.CancellationToken));
        var (same, sameOutput, _) = await Run(_dir, "diff", project, "--no-build");
        Assert.Equal((0, "Host/catalog.json records the catalog the build serves."), (same, sameOutput.Trim()));

        Behind(published);
        var (code, output, _) = await Run(_dir, "diff", project, "--no-build");
        var (jsonCode, json, _) = await Run(_dir, "diff", project, "--no-build", "--json");

        Assert.Equal(1, code);
        Assert.Equal([
            "Host/catalog.json doesn't record 2 changes the build makes, 1 of them breaking.",
            "Breaking: each strands a client built on Host/catalog.json, a job queued before this deploys, or an answer the platform kept.",
            "  notes.create: input.priority is gone: a caller built on catalog.json carries it, and a member the platform doesn't know is refused; a job queued under catalog.json carries it, and a member the platform doesn't know is refused. Fix: keep it, unused if need be, until nothing written or read with it is left; then remove it with its name retired, [Retired(\"priority\")] on Sample.Contracts.CreateNote.",
            "Not breaking:",
            "  notes.edit: added.",
            "Fix: keep what each breaking change strands, as its Fix says. To strand it on purpose, and for the rest, dotnet levee catalog Host/Host.csproj --write records the build's catalog, committed with the change, where its diff is reviewed.",
        ], output.TrimEnd().Split('\n').Select(l => l.TrimEnd()));
        Assert.Equal(1, jsonCode);
        using var changes = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal([("notes.create", true), ("notes.edit", false)],
            changes.RootElement.EnumerateArray().Select(c => (c.GetProperty("operation").GetString()!, c.GetProperty("breaking").GetBoolean())));

        // Written over it, without a diff first: what it records as breaking is said as it's written.
        var (rewritten, rewrittenOutput, _) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal(0, rewritten);
        Assert.Contains("It records a breaking change: each strands a client built on the catalog it replaced", rewrittenOutput, StringComparison.Ordinal);
        Assert.Contains("  notes.create: input.priority is gone", rewrittenOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.edit", rewrittenOutput, StringComparison.Ordinal);
        var (again, againOutput, _) = await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal((0, false), (again, againOutput.Contains("breaking", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Diff_needs_a_published_catalog_and_write_needs_a_project()
    {
        var project = StandIn();

        var (code, _, error) = await Run(_dir, "diff", project, "--no-build");
        var (written, _, writeError) = await Run(_dir, "catalog", AppContext.BaseDirectory, "--write");

        Assert.Equal(1, code);
        Assert.Contains("so nothing is published to compare with. Fix: dotnet levee catalog Host/Host.csproj --write, and commit it.", error, StringComparison.Ordinal);
        Assert.Equal(1, written);
        Assert.StartsWith("--write puts catalog.json beside the project it's the catalog of.", writeError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_holds_a_project_that_publishes_its_catalog_to_it()
    {
        var project = StandIn();
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /></Solution>""");
        await Run(_dir, "catalog", project, "--no-build", "--write");

        var (green, greenOutput, _) = await Run(_dir, "check", _dir);
        Assert.Equal((0, "No LEVEE findings in 1 projects. The catalog the build serves is the one published (Host/catalog.json)."), (green, greenOutput.Trim()));

        Behind(Path.Combine(_dir, "Host", "catalog.json"));
        var (code, output, _) = await Run(_dir, "check", _dir);
        var (jsonCode, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal(1, code);
        Assert.Contains("  notes.create: input.priority is gone", output, StringComparison.Ordinal);
        Assert.Equal("Not green: Host/catalog.json doesn't record 2 changes the build makes (1 breaking).", output.TrimEnd().Split('\n')[^1].TrimEnd());
        Assert.Equal(1, jsonCode);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal([("catalog", "Host", true), ("catalog", "Host", false)], entries.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("rule").GetString()!, e.GetProperty("project").GetString()!, e.GetProperty("breaking").GetBoolean())));
        Assert.All(entries.RootElement.EnumerateArray(), e => Assert.EndsWith("catalog.json", e.GetProperty("file").GetString(), StringComparison.Ordinal));

        // One that can't be read is named, and isn't green, without ending the check: another project's changes are still reported.
        var second = StandIn("Worker");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /><Project Path="Worker/Worker.csproj" /></Solution>""");
        await Run(_dir, "catalog", second, "--no-build", "--write");
        Behind(Path.Combine(_dir, "Worker", "catalog.json"));
        foreach (var unreadable in new[] { "[{\"name\": \"notes.create\"}]", "[null]" })
        {
            File.WriteAllText(Path.Combine(_dir, "Host", "catalog.json"), unreadable);
            var (unread, unreadOutput, _) = await Run(_dir, "check", _dir);
            Assert.Equal(1, unread);
            Assert.Contains("Host/catalog.json: not compared. ", unreadOutput, StringComparison.Ordinal);
            Assert.Contains("isn't a catalog dotnet levee catalog writes", unreadOutput, StringComparison.Ordinal);
            Assert.Contains("  notes.create: input.priority is gone", unreadOutput, StringComparison.Ordinal);
            Assert.Equal("Not green: Worker/catalog.json doesn't record 2 changes the build makes (1 breaking); Host/catalog.json wasn't compared with the build.",
                unreadOutput.TrimEnd().Split('\n')[^1].TrimEnd());
        }
    }

    [Fact]
    public async Task Check_holds_the_first_catalog_written_over_the_scaffolds_as_stranding_no_one_and_every_one_after_it()
    {
        var project = StandIn();
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /></Solution>""");
        var published = Path.Combine(_dir, "Host", "catalog.json");
        File.WriteAllText(published, NewApp.Templates("Acme.Billing", global::Levee.Cli.Cli.Version, packageSource: null)["src/Acme.Billing.Host/catalog.json"]);

        var (code, json, _) = await Run(_dir, "check", _dir, "--json");
        using (var entries = System.Text.Json.JsonDocument.Parse(json))
        {
            Assert.Equal(1, code);
            var entry = Assert.Single(entries.RootElement.EnumerateArray());
            Assert.Equal(("catalog", false), (entry.GetProperty("rule").GetString(), entry.GetProperty("breaking").GetBoolean()));
        }
        var (_, output, _) = await Run(_dir, "check", _dir);
        Assert.Equal("Not green: Host/catalog.json doesn't record 1 change the build makes.", output.TrimEnd().Split('\n')[^1].TrimEnd());

        await Run(_dir, "catalog", project, "--no-build", "--write");
        Assert.Equal(0, (await Run(_dir, "check", _dir)).Code);

        Behind(published);
        var (later, laterOutput, _) = await Run(_dir, "check", _dir);
        Assert.Equal(1, later);
        Assert.Equal("Not green: Host/catalog.json doesn't record 2 changes the build makes (1 breaking).", laterOutput.TrimEnd().Split('\n')[^1].TrimEnd());
    }

    [Fact]
    public async Task Catalog_of_a_directory_holding_a_project_reads_that_projects_build()
    {
        var project = Directory.CreateDirectory(Path.Combine(_dir, "App.Composition")).FullName;
        await File.WriteAllTextAsync(Path.Combine(project, "App.Composition.csproj"),
            $"<Project><PropertyGroup><TargetPath>{Path.Combine(AppContext.BaseDirectory, "Sample.Application.dll")}</TargetPath></PropertyGroup></Project>",
            TestContext.Current.CancellationToken);

        var (code, output, _) = await Run(_dir, "catalog", project, "--no-build");

        Assert.Equal(0, code);
        Assert.Contains("notes.create ", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_of_a_project_reads_what_its_build_references_not_every_roled_assembly_beside_it()
    {
        using var stray = new Generated();
        var strayed = stray.Compile("Contracts", "Stray.Contracts", [.. Generated.Framework(Generated.Runtime), .. stray.Levee()], Generated.Usings,
            """using Levee; namespace Stray; [Operation("stray.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        // The Sample's build, and beside it a roled assembly nothing in that build references.
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var dll in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            File.Copy(dll, Path.Combine(output, Path.GetFileName(dll)));
        }
        File.Copy(strayed, Path.Combine(output, "Stray.Contracts.dll"));
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"));

        var (code, served, _) = await Run(_dir, "catalog", project, "--no-build", "--json");
        var (_, beside, _) = await Run(_dir, "catalog", output, "--json");
        var (_, alone, _) = await Run(_dir, "catalog", stray.Directory, "--json");

        Assert.Equal(0, code);
        Assert.Contains(CatalogFile.Parse(served, "the build").Operations, o => o.Name == "notes.create");
        Assert.DoesNotContain(CatalogFile.Parse(served, "the build").Operations, o => o.Name == "stray.ping");
        // A directory is every assembly in it: what its composition serves, when one is there, else what they declare.
        Assert.Contains(CatalogFile.Parse(beside, "the directory").Operations, o => o.Name == "notes.create");
        Assert.DoesNotContain(CatalogFile.Parse(beside, "the directory").Operations, o => o.Name == "stray.ping");
        Assert.Contains(CatalogFile.Parse(alone, "the directory").Operations, o => o.Name == "stray.ping");
    }

    [Fact]
    public void Catalog_of_a_host_is_what_its_composition_serves_not_a_contracts_project_it_only_calls()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings,
            """using Levee; namespace App; [Operation("notes.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings,
            """using Levee; namespace Remote; [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var application = build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(contracts)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public Task<Result<int>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<int>.Success(1));
            }
            """);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, MetadataReference.CreateFromFile(contracts), MetadataReference.CreateFromFile(application)],
            Generated.Usings, "namespace App; internal static class Wiring;");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(composition), MetadataReference.CreateFromFile(remote)],
            Generated.Usings, "namespace App; public static class Calls { public static System.Type Served => typeof(Levee.Generated.LeveeComposition); public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Equal(["notes.ping"], CatalogCommand.Read(host).Operations.Select(o => o.Name));
        Assert.Equal(["notes.ping"], CatalogCommand.Read(build.Directory).Operations.Select(o => o.Name));
    }

    [Fact]
    public void Catalog_of_a_host_that_only_calls_serves_nothing()
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var remote = build.Compile("Contracts", "Remote.Contracts", framework, Generated.Usings,
            """using Levee; namespace Remote; [Operation("remote.ping", "member", Platform = true)] public sealed record Ping() : IOperation<int>;""");
        var host = build.Compile("Host", "App.Host", [.. framework, MetadataReference.CreateFromFile(remote)], Generated.Usings,
            "namespace App; public static class Calls { public static System.Type Remote => typeof(Remote.Ping); }");

        Assert.Empty(CatalogCommand.Read(host).Operations);
    }

    [Fact]
    public async Task Catalog_of_a_directory_holding_several_projects_asks_which()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "A.csproj"), "<Project />", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_dir, "B.csproj"), "<Project />", TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(_dir, "catalog", _dir);

        Assert.Equal(1, code);
        Assert.Contains("holds several projects. Fix: name the one to read", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Catalog_of_a_librarys_output_finds_its_packages_where_its_deps_json_says_restore_put_them()
    {
        // A library's build copies its project references, not its packages: Levee here is only in the packages folder.
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var sample in Directory.GetFiles(AppContext.BaseDirectory, "Sample.*.dll"))
        {
            File.Copy(sample, Path.Combine(output, Path.GetFileName(sample)));
        }
        var packages = Path.Combine(_dir, "packages");
        Directory.CreateDirectory(Path.Combine(packages, "levee", "9.9.9", "lib", "net10.0"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Levee.dll"), Path.Combine(packages, "levee", "9.9.9", "lib", "net10.0", "Levee.dll"));
        File.WriteAllText(Path.Combine(output, "Sample.Application.deps.json"), """
            {
              "targets": { ".NETCoreApp,Version=v10.0": {
                "Sample.Application/1.0.0": { "dependencies": { "Levee": "9.9.9" }, "runtime": { "Sample.Application.dll": {} } },
                "Levee/9.9.9": { "runtime": { "lib/net10.0/Levee.dll": {} } } } },
              "libraries": {
                "Sample.Application/1.0.0": { "type": "project" },
                "Levee/9.9.9": { "type": "package", "path": "levee/9.9.9" } }
            }
            """);

        Assert.Contains(CatalogCommand.Read(output, [packages]).Operations, o => o.Name == "notes.create");
    }

    [Fact]
    public void Catalog_reads_the_operations_of_a_roled_assembly_restore_put_in_the_packages_folder()
    {
        // The app's Contracts shipped as a package: its operations are only where the deps.json says restore put it.
        var packages = Path.Combine(_dir, "packages");
        var output = ContractsRestoredTo(packages);

        Assert.Contains(CatalogCommand.Read(output, [packages]).Operations, o => o.Name == "notes.create");
    }

    /// <summary>The Sample's Application built alone, its Contracts restored as a package to <paramref name="packages"/>: the deps.json naming it there.</summary>
    private string ContractsRestoredTo(string packages)
    {
        var output = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        foreach (var sample in Directory.GetFiles(AppContext.BaseDirectory, "Sample.*.dll").Where(f => !f.EndsWith("Sample.Contracts.dll", StringComparison.Ordinal)))
        {
            File.Copy(sample, Path.Combine(output, Path.GetFileName(sample)));
        }
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Levee.dll"), Path.Combine(output, "Levee.dll"));
        Directory.CreateDirectory(Path.Combine(packages, "sample.contracts", "1.0.0", "lib", "net10.0"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample.Contracts.dll"), Path.Combine(packages, "sample.contracts", "1.0.0", "lib", "net10.0", "Sample.Contracts.dll"));
        File.WriteAllText(Path.Combine(output, "Sample.Application.deps.json"), """
            {
              "targets": { ".NETCoreApp,Version=v10.0": {
                "Sample.Application/1.0.0": { "dependencies": { "Sample.Contracts": "1.0.0" }, "runtime": { "Sample.Application.dll": {} } },
                "Sample.Contracts/1.0.0": { "runtime": { "lib/net10.0/Sample.Contracts.dll": {} } } } },
              "libraries": {
                "Sample.Application/1.0.0": { "type": "project" },
                "Sample.Contracts/1.0.0": { "type": "package", "path": "sample.contracts/1.0.0" } }
            }
            """);
        return output;
    }

    [Fact]
    public async Task Catalog_of_a_project_reads_its_packages_from_the_folders_its_restore_resolved()
    {
        // A NuGet.Config of the app's put its packages somewhere of its own; restore's assets file says where.
        var packages = Path.Combine(_dir, "own-packages");
        var output = ContractsRestoredTo(packages);
        var assets = Path.Combine(_dir, "project.assets.json");
        File.WriteAllText(assets, $$"""{ "version": 3, "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(packages + Path.DirectorySeparatorChar)}}: {} } }""");
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"), assets: assets);

        var (code, json, error) = await Run(_dir, "catalog", project, "--no-build", "--json");

        Assert.True(code == 0, error);
        Assert.Contains(CatalogFile.Parse(json, "the build").Operations, o => o.Name == "notes.create");
    }

    [Fact]
    public async Task Catalog_names_a_package_its_deps_json_says_restore_put_somewhere_it_isnt()
    {
        var output = ContractsRestoredTo(Path.Combine(_dir, "elsewhere"));
        var assets = Path.Combine(_dir, "project.assets.json");
        File.WriteAllText(assets, $$"""{ "version": 3, "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_dir, "empty") + Path.DirectorySeparatorChar)}}: {} } }""");
        var project = StandIn(build: Path.Combine(output, "Sample.Application.dll"), assets: assets);

        var (code, _, error) = await Run(_dir, "catalog", project, "--no-build", "--json");

        Assert.Equal(1, code);
        Assert.Contains("references Sample.Contracts, which its deps.json says restore put at sample.contracts/1.0.0/lib/net10.0/Sample.Contracts.dll", error, StringComparison.Ordinal);
        Assert.Contains("Fix: restore the project", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_of_an_assembly_whose_references_cant_be_found_says_so()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample.Contracts.dll"), Path.Combine(_dir, "Sample.Contracts.dll"));

        var (code, _, error) = await Run(_dir, "catalog", Path.Combine(_dir, "Sample.Contracts.dll"));

        Assert.Equal(1, code);
        Assert.Contains("they reference Levee, which isn't beside them", error, StringComparison.Ordinal);
        Assert.Contains("Fix: point at the project or its directory", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_compares_a_published_catalog_only_with_a_build_that_compiled()
    {
        var project = StandIn();
        await Run(_dir, "catalog", project, "--no-build", "--write");
        Directory.CreateDirectory(Path.Combine(_dir, "Broken"));
        File.WriteAllText(Path.Combine(_dir, "Broken", "Broken.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(_dir, "Broken", "Broken.cs"), "public static class Broken { public static int Read() => }");
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), """<Solution><Project Path="Host/Host.csproj" /><Project Path="Broken/Broken.csproj" /></Solution>""");

        var (code, output, _) = await Run(_dir, "check", _dir);
        var (_, json, _) = await Run(_dir, "check", _dir, "--json");

        Assert.Equal(1, code);
        Assert.Contains("Host/catalog.json: not compared. The build didn't compile", output, StringComparison.Ordinal);
        using var entries = System.Text.Json.JsonDocument.Parse(json);
        var uncompared = Assert.Single(entries.RootElement.EnumerateArray(), e => e.GetProperty("file").GetString()?.EndsWith("catalog.json", StringComparison.Ordinal) == true);
        Assert.Equal((System.Text.Json.JsonValueKind.Null, true), (uncompared.GetProperty("rule").ValueKind, uncompared.GetProperty("incomplete").GetBoolean()));
    }
}
