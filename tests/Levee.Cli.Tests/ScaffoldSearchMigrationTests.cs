using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using static Levee.Cli.Tests.ScaffoldToolTests;

namespace Levee.Cli.Tests;

/// <summary>
/// A scaffolded app's searches through its own pinned <c>dotnet ef migrations add</c>, on Levee's packages packed from this
/// build: a new table searched in one migration (the line written after it, each table's isolation named above it, where
/// the author puts it), a migration with no change (no line), a search changed (the line, written by hand too, which runs
/// twice harmlessly) and one removed (the line, written with the Host as the startup project, as a split layout runs it).
/// Then the migrations compile as written, the Tool applies them to an empty database, the Host starts on what they installed,
/// and the search answers by the field the change added. Skipped without Docker.
/// </summary>
public sealed class ScaffoldSearchMigrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-search-").FullName;

    private readonly string _container = $"levee-scaffold-search-{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 67 * 60_000;

    internal static Steps Plan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)), ("tool restore", TimeSpan.FromMinutes(2)), ("build", TimeSpan.FromMinutes(10)),
        ("migrations add Notes", TimeSpan.FromMinutes(3)), ("build Notes", TimeSpan.FromMinutes(3)), ("migrations add Nothing", TimeSpan.FromMinutes(3)),
        ("build NotesTitled", TimeSpan.FromMinutes(3)), ("migrations add NotesTitled", TimeSpan.FromMinutes(3)), ("build Labels", TimeSpan.FromMinutes(3)),
        ("migrations add Labels", TimeSpan.FromMinutes(3)), ("rebuild", TimeSpan.FromMinutes(4)), ("postgres", TimeSpan.FromMinutes(2)),
        ("tool", TimeSpan.FromMinutes(2)), ("host", TimeSpan.FromMinutes(2)), ("probe", TimeSpan.FromMinutes(3)));

    public void Dispose()
    {
        try
        {
            using var docker = Process.Start(new ProcessStartInfo("docker", ["rm", "--force", "--volumes", _container])
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            docker.WaitForExit(TimeSpan.FromMinutes(1));
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        Directory.Delete(_dir, recursive: true);
    }

    [Fact(Timeout = Timeout)]
    public async Task Dotnet_ef_writes_each_changed_searchs_line_and_the_app_migrates_and_answers_on_it()
    {
        if (ScaffoldDevTests.Docker() is { } why)
        {
            Assert.Skip($"The database is Postgres in Docker: {why}.");
        }
        var steps = Plan();
        var (packages, version) = await LeveePackages.PackedAsync(steps.Next("pack"), Ct);
        using (var said = new StringWriter())
        {
            Assert.True(await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--composition", "--tool", "--package-source", packages, "--no-build"], said, said, _dir, ct: Ct) == 0,
                said.ToString());
        }
        var app = Path.Combine(_dir, "Acme.Billing");
        var src = Path.Combine(app, "src");
        var adapters = Path.Combine(src, "Acme.Billing.Adapters");
        var host = Path.Combine(src, "Acme.Billing.Host");
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{(global::Levee.Cli.Cli.Version)}\"", $"Version=\"{version}\"");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var restored = new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") };
        var feeds = $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """;
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", feeds);

        Directory.CreateDirectory(Path.Combine(src, "Acme.Billing.Domain", "Notes"));
        await File.WriteAllTextAsync(Path.Combine(src, "Acme.Billing.Domain", "Notes", "Note.cs"), """
            namespace Acme.Billing.Domain.Notes;

            public sealed class Note
            {
                public Guid Id { get; private set; }

                public string Tenant { get; private set; } = "";

                public string Text { get; private set; } = "";

                public string? Title { get; private set; }
            }

            public sealed class Label
            {
                public Guid Id { get; private set; }

                public string Tenant { get; private set; } = "";

                public string Name { get; private set; } = "";
            }

            """, Ct);
        // notes declares its isolation; labels' is written by hand.
        var context = Path.Combine(adapters, "AppDbContext.cs");
        await Edit(context, "        modelBuilder.AddLeveeAudit();", """
                    modelBuilder.AddLeveeAudit();
                    modelBuilder.Entity<Acme.Billing.Domain.Notes.Note>(e =>
                    {
                        e.ToTable("notes");
                        e.HasKey(n => n.Id);
                        e.Property(n => n.Id).ValueGeneratedNever();
                        e.HasScopeIsolation(n => n.Tenant);
                        e.Ignore(n => n.Title);
                        e.HasSearch(s => s.Words(n => n.Text));
                    });
                    modelBuilder.Entity<Acme.Billing.Domain.Notes.Label>(e =>
                    {
                        e.ToTable("labels");
                        e.HasKey(l => l.Id);
                        e.Property(l => l.Id).ValueGeneratedNever();
                        e.HasSearch(s => s.Words(l => l.Name));
                    });
            """);
        // The Host as dotnet ef's startup project too, which references its design package for that.
        await Edit(Path.Combine(host, "Acme.Billing.Host.csproj"), "</Project>", """
              <ItemGroup>
                <PackageReference Include="Microsoft.EntityFrameworkCore.Design" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        var manifest = Path.Combine(app, ".config", "dotnet-tools.json");
        var tools = JsonNode.Parse(await File.ReadAllTextAsync(manifest, Ct))!;
        tools["tools"]!.AsObject().Remove("levee.cli");
        await File.WriteAllTextAsync(manifest, tools.ToJsonString(), Ct);
        var restore = await Processes.DotnetAsync(app, ["tool", "restore"], steps.Next("tool restore"), Ct, restored);
        Assert.True(restore.Code == 0, restore.Output);
        await BuildAsync(app, steps.Next("build"), restored);

        // A new table searched: EF's table, then the line, each table's isolation named above it.
        var notes = await AddAsync(app, "Notes", adapters, steps.Next("migrations add Notes"), restored);
        Assert.Contains("CreateTable(", notes.Up, StringComparison.Ordinal);
        const string NotesIsolation = "// notes is searched and made here: its isolation goes above this line (migrationBuilder.EnableDeclaredIsolation(TargetModel)).";
        const string LabelsIsolation = "// labels is searched and made here: its isolation goes above this line (migrationBuilder.EnableScopeIsolation(\"labels\", \"<YourScopeColumn>\")).";
        Assert.Contains(NotesIsolation, notes.Up, StringComparison.Ordinal);
        Assert.Contains(LabelsIsolation, notes.Up, StringComparison.Ordinal);
        Assert.EndsWith("migrationBuilder.EnableDeclaredSearch(TargetModel); // each table's search as its mapping declared it when this was written", notes.Up.TrimEnd());
        // As the comments say.
        await Edit(notes.Path, NotesIsolation, "migrationBuilder.EnableDeclaredIsolation(TargetModel);");
        await Edit(notes.Path, LabelsIsolation, "migrationBuilder.EnableScopeIsolation(\"labels\", \"Tenant\");");
        await BuildAsync(app, steps.Next("build Notes"), restored);

        // Nothing changed: an empty migration, as before.
        var nothing = await AddAsync(app, "Nothing", adapters, steps.Next("migrations add Nothing"), restored);
        Assert.Equal("", nothing.Up.Trim());

        // A field added and the typos tightened: the line, nothing named above it; and the author's own beside it, run twice.
        await Edit(context, "e.Ignore(n => n.Title);", "e.Property(n => n.Title);");
        await Edit(context, "s.Words(n => n.Text));", "s.Words(n => n.Text, n => n.Title).Typos(SearchTypos.None));");
        await BuildAsync(app, steps.Next("build NotesTitled"), restored);
        var titled = await AddAsync(app, "NotesTitled", adapters, steps.Next("migrations add NotesTitled"), restored);
        Assert.Contains("AddColumn<string>(", titled.Up, StringComparison.Ordinal);
        Assert.DoesNotContain("isolation", titled.Up, StringComparison.Ordinal);
        await Edit(titled.Path, "when this was written", "when this was written\n            migrationBuilder.EnableDeclaredSearch(TargetModel);");

        // labels no longer searched: the line, written with the Host as the startup project.
        await Edit(context, "e.HasSearch(s => s.Words(l => l.Name));", "e.Property(l => l.Name);");
        await BuildAsync(app, steps.Next("build Labels"), restored);
        var unsearched = await AddAsync(app, "LabelsUnsearched", host, steps.Next("migrations add Labels"), restored);
        Assert.Equal("migrationBuilder.EnableDeclaredSearch(TargetModel); // each table's search as its mapping declared it when this was written", unsearched.Up.Trim());

        // Each as written, compiled.
        await BuildAsync(app, steps.Next("rebuild"), restored);

        var started = await Processes.RunAsync(new ProcessStartInfo("docker", ["run", "--detach", "--name", _container, "--env", $"POSTGRES_PASSWORD={Owner}",
            "--publish", "127.0.0.1::5432", "postgres:17-alpine"]), steps.Next("postgres"), Ct);
        Assert.True(started.Code == 0, started.Output);
        var port = await PortAsync(_container);
        var owner = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = port, Database = "postgres", Username = "postgres", Password = Owner, Pooling = false }.ConnectionString;
        await ReadyAsync(owner);

        var toolBin = Path.Combine(src, "Acme.Billing.Tool", "bin", Configuration, "net10.0");
        // The Tool runs the migrations, as a Host would run Levee, without EF's design package.
        Assert.False(File.Exists(Path.Combine(toolBin, "Microsoft.EntityFrameworkCore.Design.dll")));
        var run = new ProcessStartInfo("dotnet", [Path.Combine(toolBin, "Acme.Billing.Tool.dll")]) { WorkingDirectory = _dir };
        foreach (var (key, value) in Logins(port, owner: true, AppPassword))
        {
            run.Environment[key] = value;
        }
        var tool = await Processes.RunAsync(run, steps.Next("tool"), Ct);
        Assert.True(tool.Code == 0, tool.Output);
        Assert.Equal("notes:ready", await ScalarAsync(owner, "select string_agg(relation::regclass::text || ':' || state, ',') from public.levee_search_index"));
        await HostReadyAsync(Path.Combine(host, "bin", Configuration, "net10.0"), port, steps.Next("host"));

        // Found by the field the change added, as the app's role in its tenant.
        await using (var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(owner) { Username = "app", Password = AppPassword }.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var write = new NpgsqlCommand("""
                select set_config('levee.scope', 'acme', true);
                insert into notes ("Id", "Tenant", "Text", "Title") values (gen_random_uuid(), 'acme', 'quarterly numbers', 'Zephyrine');
                """, connection, tx))
            {
                await write.ExecuteNonQueryAsync(Ct);
            }
            await using var search = new NpgsqlCommand("select count(*) from public.levee_search('notes', 'zephyrine', 10)", connection, tx);
            Assert.Equal(1L, await search.ExecuteScalarAsync(Ct));
        }

        await ProbeAsync(packages, version, machine, steps.Next("probe"));
    }

    /// <summary>
    /// A project generating no AssemblyInfo, on the packed package: the reference to Levee's design-time services still compiled
    /// in, and still there after a build that recompiles a changed source.
    /// </summary>
    private async Task ProbeAsync(string packages, string version, string machine, TimeSpan limit)
    {
        var probe = Path.Combine(_dir, "probe");
        Directory.CreateDirectory(probe);
        await File.WriteAllTextAsync(Path.Combine(probe, "nuget.config"), $"""
            <configuration>
              <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources><clear /><add key="levee" value="{packages}" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources>
            </configuration>
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(probe, "Probe.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                <LeveeRole>Adapter</LeveeRole>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Levee.EntityFrameworkCore" Version="{version}" />
              </ItemGroup>
            </Project>
            """, Ct);
        var source = Path.Combine(probe, "Probe.cs");
        var deadline = DateTime.UtcNow + limit;
        foreach (var text in new[] { "namespace Probe; public static class One;", "namespace Probe; public static class Two;" })
        {
            await File.WriteAllTextAsync(source, text, Ct);
            var build = await Processes.DotnetAsync(probe, ["build", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers], deadline - DateTime.UtcNow, Ct,
                new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") });
            Assert.True(build.Code == 0, build.Output);
            var compiled = await File.ReadAllBytesAsync(Path.Combine(probe, "bin", Configuration, "net10.0", "Probe.dll"), Ct);
            Assert.True(compiled.AsSpan().IndexOf("Levee.EntityFrameworkCore.LeveeDesignTimeServices, Levee.EntityFrameworkCore"u8) >= 0, text);
        }
    }

    /// <summary>The solution whole, as a single project built by a path through a symlink (macOS's /var) misses its references' outputs.</summary>
    private static async Task BuildAsync(string app, TimeSpan limit, Dictionary<string, string> restored)
    {
        var build = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers], limit, Ct, restored);
        Assert.True(build.Code == 0, build.Output);
    }

    /// <summary><c>dotnet ef migrations add</c> into the Adapters, from <paramref name="startup"/>, and the migration it wrote.</summary>
    private static async Task<Written> AddAsync(string app, string name, string startup, TimeSpan limit, Dictionary<string, string> restored)
    {
        var adapters = Path.Combine(app, "src", "Acme.Billing.Adapters");
        var add = await Processes.DotnetAsync(app, ["ef", "migrations", "add", name, "--project", adapters, "--startup-project", startup,
            "--configuration", Configuration, "--no-build"], limit, Ct, restored);
        Assert.True(add.Code == 0, add.Output);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(adapters, "Migrations"), $"*_{name}.cs"));
        var code = (await File.ReadAllTextAsync(path, Ct)).TrimStart('\uFEFF');
        Assert.Equal(code.Contains("EnableDeclaredSearch", StringComparison.Ordinal) ? 1 : 0,
            code.Split('\n').Count(l => l.Trim() == "using Levee.EntityFrameworkCore;"));
        var up = code[(code.IndexOf('{', code.IndexOf("void Up(", StringComparison.Ordinal)) + 1)..code.IndexOf("/// <inheritdoc />\n        protected override void Down", StringComparison.Ordinal)];
        var down = code[code.IndexOf("void Down(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("EnableDeclaredSearch", down, StringComparison.Ordinal);
        return new(path, up.TrimEnd().TrimEnd('}'));
    }

    private sealed record Written(string Path, string Up);
}
