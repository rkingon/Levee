using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Npgsql;

namespace Levee.Cli.Tests;

/// <summary>
/// A scaffolded app taken to a database outside <c>dotnet levee dev</c>, as its first deploy takes it: its next migration
/// written by its own pinned dotnet ef from the design-time factory and snapshot it ships with; its Tool run as the owner on
/// an empty database (only its owner there), making the roles the Hosts connect as and granting them, the drains' role among
/// them once the app adds it there with the drain it composes; then its Host, composing that drain, started on those logins, as its generated pipeline fixture starts it too. A password is the role's from when the Tool made it: a
/// rerun given another changes nothing, and a run refused partway leaves no login behind. On Levee's packages packed from
/// this build; skipped without Docker.
/// </summary>
public sealed class ScaffoldToolTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-tool-").FullName;

    private readonly string _container = $"levee-scaffold-tool-{Guid.NewGuid():N}";

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private const string Owner = "levee-owner-password";

    // Quoted, as a password may be: the server quotes it, never the Tool.
    private const string AppPassword = "it's an app's";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 51 * 60_000;

    internal static Steps Plan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)), ("tool restore", TimeSpan.FromMinutes(2)), ("build", TimeSpan.FromMinutes(10)),
        ("migrations add", TimeSpan.FromMinutes(4)), ("rebuild", TimeSpan.FromMinutes(4)), ("pipeline test", TimeSpan.FromMinutes(4)),
        ("postgres", TimeSpan.FromMinutes(2)), ("tool", TimeSpan.FromMinutes(2)), ("host", TimeSpan.FromMinutes(2)),
        ("tool again", TimeSpan.FromMinutes(2)), ("tool refused", TimeSpan.FromMinutes(2)));

    private readonly Steps _steps = Plan();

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

    private static async Task Edit(string path, string from, string to)
    {
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    [Fact(Timeout = Timeout)]
    public async Task The_scaffolds_Tool_sets_an_empty_database_up_for_its_Host_and_a_drain_outside_dev()
    {
        if (ScaffoldDevTests.Docker() is { } why)
        {
            Assert.Skip($"The database is Postgres in Docker: {why}.");
        }
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);
        using (var said = new StringWriter())
        {
            Assert.True(await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--api-access", "--composition", "--package-source", packages, "--no-build"], said, said, _dir, ct: Ct) == 0,
                said.ToString());
        }
        var app = Path.Combine(_dir, "Acme.Billing");
        var src = Path.Combine(app, "src");
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        await Edit(Path.Combine(app, "Directory.Packages.props"), "<PackageVersion Include=\"Levee.ApiAccess\"",
            $"<PackageVersion Include=\"Levee.Events\" Version=\"{version}\" />\n    <PackageVersion Include=\"Levee.ApiAccess\"");
        // Restored into the run's own folder, everything else found where the machine's restores already put it.
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var restored = new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") };
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);

        // Product events drained to JSON Lines, as the drains' own role.
        await Edit(Path.Combine(src, "Acme.Billing.Adapters", "Acme.Billing.Adapters.csproj"), "<PackageReference Include=\"Levee.ApiAccess\" />",
            "<PackageReference Include=\"Levee.ApiAccess\" />\n    <PackageReference Include=\"Levee.Events\" />");
        // Declared where the app composes, its login named: the Tool calls the same registration and makes and grants the drain's role, unedited.
        var composition = Path.Combine(src, "Acme.Billing.Composition", "AcmeBillingComposition.cs");
        await Edit(composition, ".CredentialLeads(AcmeBillingCredentials.Leads));", """
            .CredentialLeads(AcmeBillingCredentials.Leads)
                    .Events(e => e.Drain("lines", EventsFrom.Now, _ => new JsonLinesEventDrain(Path.Combine(AppContext.BaseDirectory, "events")), d => d.Login = "drain")));
            """);
        await Edit(composition, "using Levee;\n", "using Levee;\nusing Levee.Events;\n");

        // A table of the app's, its migration written by the dotnet ef the scaffold pins, from its design-time factory and snapshot.
        Directory.CreateDirectory(Path.Combine(src, "Acme.Billing.Domain", "Notes"));
        await File.WriteAllTextAsync(Path.Combine(src, "Acme.Billing.Domain", "Notes", "Note.cs"), """
            namespace Acme.Billing.Domain.Notes;

            public sealed class Note
            {
                public Guid Id { get; private set; }

                public string Tenant { get; private set; } = "";

                public string Text { get; private set; } = "";
            }

            """, Ct);
        await Edit(Path.Combine(src, "Acme.Billing.Adapters", "AppDbContext.cs"), "        modelBuilder.AddLeveeAudit();", """
                    modelBuilder.AddLeveeAudit();
                    modelBuilder.Entity<Acme.Billing.Domain.Notes.Note>(e =>
                    {
                        e.ToTable("notes");
                        e.HasKey(n => n.Id);
                        e.Property(n => n.Id).ValueGeneratedNever();
                        e.HasScopeIsolation(n => n.Tenant);
                    });
            """);
        // The CLI's own entry is no feed's at the version the scaffold pinned; this test runs the CLI in-process.
        var manifest = Path.Combine(app, ".config", "dotnet-tools.json");
        var tools = JsonNode.Parse(await File.ReadAllTextAsync(manifest, Ct))!;
        tools["tools"]!.AsObject().Remove("levee.cli");
        await File.WriteAllTextAsync(manifest, tools.ToJsonString(), Ct);
        var restore = await Processes.DotnetAsync(app, ["tool", "restore"], _steps.Next("tool restore"), Ct, restored);
        Assert.True(restore.Code == 0, restore.Output);
        var build = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers], _steps.Next("build"), Ct, restored);
        Assert.True(build.Code == 0, build.Output);
        var add = await Processes.DotnetAsync(app, ["ef", "migrations", "add", "Notes", "--project", Path.Combine(src, "Acme.Billing.Adapters"),
            "--startup-project", Path.Combine(src, "Acme.Billing.Adapters"), "--configuration", Configuration, "--no-build"], _steps.Next("migrations add"), Ct, restored);
        Assert.True(add.Code == 0, add.Output);
        var notes = Assert.Single(Directory.GetFiles(Path.Combine(src, "Acme.Billing.Adapters", "Migrations"), "*_Notes.cs"));
        var written = (await File.ReadAllTextAsync(notes, Ct)).TrimStart('﻿');
        Assert.Contains("name: \"notes\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("levee_audit", written, StringComparison.Ordinal);
        Assert.DoesNotContain("AddLeveeSchema", written, StringComparison.Ordinal);
        var held = "using Levee.EntityFrameworkCore;\n" + written.Replace("""
                    }

                    /// <inheritdoc />
                    protected override void Down
            """.ReplaceLineEndings(), """
                        migrationBuilder.EnableDeclaredIsolation(TargetModel);
                    }

                    /// <inheritdoc />
                    protected override void Down
            """.ReplaceLineEndings(), StringComparison.Ordinal);
        Assert.Contains("EnableDeclaredIsolation(TargetModel)", held, StringComparison.Ordinal);
        await File.WriteAllTextAsync(notes, held, Ct);

        var rebuild = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers], _steps.Next("rebuild"), Ct, restored);
        Assert.True(rebuild.Code == 0, rebuild.Output);
        // The generated fixture, as it is, on the database its migrations make: the drains' role made and given to the Host
        // as the Composition's registration declares the drain, read as the Tool reads it.
        var pipeline = await Processes.DotnetAsync(app, [Path.Combine(_dir, "Acme.Billing", "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.Health.PingTests"], _steps.Next("pipeline test"), Ct);
        Assert.True(pipeline.Code == 0, pipeline.Output);
        Assert.Contains("Total: 1, Errors: 0, Failed: 0, Skipped: 0", pipeline.Output, StringComparison.Ordinal);

        // An empty database: its owner alone, no role, no schema of Levee's.
        var started = await Processes.RunAsync(new ProcessStartInfo("docker", ["run", "--detach", "--name", _container, "--env", $"POSTGRES_PASSWORD={Owner}",
            "--publish", "127.0.0.1::5432", "postgres:17-alpine"]), _steps.Next("postgres"), Ct);
        Assert.True(started.Code == 0, started.Output);
        var port = await PortAsync();
        var owner = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = port, Database = "postgres", Username = "postgres", Password = Owner, Pooling = false }.ConnectionString;
        await ReadyAsync(owner);

        var tool = Path.Combine(src, "Acme.Billing.Tool", "bin", Configuration, "net10.0", "Acme.Billing.Tool.dll");
        var first = await RunAsync(tool, Logins(port, owner: true, AppPassword), _steps.Next("tool"));
        Assert.True(first.Code == 0, first.Output);
        Assert.Contains("Migrated.", first.Output, StringComparison.Ordinal);
        Assert.StartsWith("00000000000000_Initial,", (string?)await ScalarAsync(owner, "select string_agg(\"MigrationId\", ',' order by \"MigrationId\") from \"__EFMigrationsHistory\""),
            StringComparison.Ordinal);
        Assert.Equal(true, await ScalarAsync(owner, "select has_table_privilege('drain', 'public.levee_audit', 'select') and has_table_privilege('app', 'public.notes', 'insert')"));

        await HostReadyAsync(Path.Combine(src, "Acme.Billing.Host", "bin", Configuration, "net10.0"), port, _steps.Next("host"));

        // Run again, as every deploy runs it, given another password: the roles keep the ones they were made with.
        var again = await RunAsync(tool, Logins(port, owner: true, "another"), _steps.Next("tool again"));
        Assert.True(again.Code == 0, again.Output);
        await LogsInAsync(port, "app", AppPassword);

        // A run the drains' grants refuse (the app's own role named for them) after naming a new jobs login: nothing of it holds.
        var refusedLogins = Logins(port, owner: true, AppPassword);
        refusedLogins["Postgres__Logins__jobs__Username"] = "jobs_next";
        refusedLogins["Postgres__Logins__drain__Username"] = "app";
        var refused = await RunAsync(tool, refusedLogins, _steps.Next("tool refused"));
        Assert.NotEqual(0, refused.Code);
        Assert.Contains("the app's runtime role", refused.Output, StringComparison.Ordinal);
        Assert.Equal(false, await ScalarAsync(owner, "select exists (select from pg_roles where rolname = 'jobs_next')"));
        await LogsInAsync(port, "app", AppPassword);
    }

    internal const int PlainTimeout = 30 * 60_000;

    internal static Steps PlainPlan() => new(PlainTimeout, ("pack", TimeSpan.FromMinutes(4)), ("build", TimeSpan.FromMinutes(10)),
        ("postgres", TimeSpan.FromMinutes(2)), ("tool", TimeSpan.FromMinutes(2)), ("tool refused", TimeSpan.FromMinutes(2)),
        ("tool in production", TimeSpan.FromMinutes(2)));

    /// <summary>
    /// The scaffold as <c>new --composition --tool</c> writes it, composing no module of Levee's: its Tool reads the owner's plan
    /// of the registration (granting no drain), as <c>dotnet levee dev</c> runs it, in Development to an empty database
    /// migrated, and in Production on to the connection, which verified TLS refuses on a server that offers none. A schema
    /// its grants refuse (0.18.0's upgrade missing) fails the run with the refusal's one line, its Fix in it.
    /// </summary>
    [Fact(Timeout = PlainTimeout)]
    public async Task A_scaffold_that_composes_no_module_runs_its_Tool_in_Development_and_Production()
    {
        if (ScaffoldDevTests.Docker() is { } why)
        {
            Assert.Skip($"The database is Postgres in Docker: {why}.");
        }
        var steps = PlainPlan();
        var (packages, version) = await LeveePackages.PackedAsync(steps.Next("pack"), Ct);
        using (var said = new StringWriter())
        {
            Assert.True(await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Plain", "--composition", "--tool", "--package-source", packages, "--no-build"], said, said, _dir, ct: Ct) == 0,
                said.ToString());
        }
        var app = Path.Combine(_dir, "Acme.Plain");
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);
        var toolProject = Path.Combine(app, "src", "Acme.Plain.Tool");
        var build = await Processes.DotnetAsync(app, ["build", "Acme.Plain.slnx", "-c", Configuration, "-nologo", "-v:q", .. Child.NoBuildServers],
            steps.Next("build"), Ct, new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") });
        Assert.True(build.Code == 0, build.Output);

        var started = await Processes.RunAsync(new ProcessStartInfo("docker", ["run", "--detach", "--name", _container, "--env", $"POSTGRES_PASSWORD={Owner}",
            "--publish", "127.0.0.1::5432", "postgres:17-alpine"]), steps.Next("postgres"), Ct);
        Assert.True(started.Code == 0, started.Output);
        var port = await PortAsync();
        var owner = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = port, Database = "postgres", Username = "postgres", Password = Owner, Pooling = false }.ConnectionString;
        await ReadyAsync(owner);

        var tool = Path.Combine(toolProject, "bin", Configuration, "net10.0", "Acme.Plain.Tool.dll");
        var development = await RunAsync(tool, Logins(port, owner: true, AppPassword), steps.Next("tool"));
        Assert.True(development.Code == 0, development.Output);
        Assert.Contains("Migrated.", development.Output, StringComparison.Ordinal);
        await ScalarAsync(owner, "drop function public.levee_policies_read_once()");
        var unupgraded = await RunAsync(tool, Logins(port, owner: true, AppPassword), steps.Next("tool refused"));
        Assert.Equal(1, unupgraded.Code);
        Assert.Single(unupgraded.Output.Split('\n'), line => line.Contains("public.levee_policies_read_once() isn't there", StringComparison.Ordinal)
            && line.Contains("Fix: as the schema's owner, add a new migration (dotnet ef migrations add LeveeUpgrade)", StringComparison.Ordinal));
        Assert.DoesNotContain("Unhandled exception", unupgraded.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Migrated.", unupgraded.Output, StringComparison.Ordinal);

        var settings = Logins(port, owner: true, AppPassword);
        settings["DOTNET_ENVIRONMENT"] = "Production";
        settings["ASPNETCORE_ENVIRONMENT"] = "Production";
        settings.Remove("Postgres__SslMode");
        var production = await RunAsync(tool, settings, steps.Next("tool in production"));
        Assert.NotEqual(0, production.Code);
        Assert.DoesNotContain("no owner's plan", production.Output, StringComparison.Ordinal);
        Assert.Contains("SSL", production.Output, StringComparison.Ordinal);
    }

    /// <summary>The settings a deployment gives the Tool (with the owner's login) or the Host (without), each login's password its own.</summary>
    private static Dictionary<string, string> Logins(int port, bool owner, string appPassword)
    {
        var settings = new Dictionary<string, string>
        {
            // Development for a server with no TLS; the rest is as any deployment sets it.
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["Postgres__Host"] = "127.0.0.1",
            ["Postgres__Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres__Database"] = "postgres",
            ["Postgres__SslMode"] = "Disable",
            ["Postgres__Logins__app__Username"] = "app",
            ["Postgres__Logins__app__Password"] = appPassword,
            ["Postgres__Logins__jobs__Username"] = "jobs",
            ["Postgres__Logins__jobs__Password"] = "jobs-password",
            ["Postgres__Logins__drain__Username"] = "drain",
            ["Postgres__Logins__drain__Password"] = "drain-password",
        };
        if (owner)
        {
            settings["Postgres__Logins__owner__Username"] = "postgres";
            settings["Postgres__Logins__owner__Password"] = Owner;
        }
        return settings;
    }

    private async Task<(int Code, string Output)> RunAsync(string dll, Dictionary<string, string> settings, TimeSpan limit)
    {
        var start = new ProcessStartInfo("dotnet", [dll]) { WorkingDirectory = _dir };
        foreach (var (key, value) in settings)
        {
            start.Environment[key] = value;
        }
        return await Processes.RunAsync(start, limit, Ct);
    }

    /// <summary>The Host started as a deployment starts it, on the app's logins alone, until it answers ready; then stopped.</summary>
    private static async Task HostReadyAsync(string bin, int port, TimeSpan limit)
    {
        var url = $"http://127.0.0.1:{FreePort()}";
        var start = new ProcessStartInfo("dotnet", [Path.Combine(bin, "Acme.Billing.Host.dll"), "--urls", url])
        {
            WorkingDirectory = bin, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var (key, value) in Logins(port, owner: false, AppPassword))
        {
            start.Environment[key] = value;
        }
        var said = new System.Text.StringBuilder();
        using var host = Process.Start(start)!;
        host.OutputDataReceived += (_, e) => { lock (said) { said.AppendLine(e.Data); } };
        host.ErrorDataReceived += (_, e) => { lock (said) { said.AppendLine(e.Data); } };
        host.BeginOutputReadLine();
        host.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(5) };
            for (var deadline = DateTime.UtcNow + limit; ; await Task.Delay(500, Ct))
            {
                Assert.False(host.HasExited, $"The Host stopped (exit {(host.HasExited ? host.ExitCode : 0)}):\n{said}");
                Assert.True(DateTime.UtcNow < deadline, $"The Host wasn't ready in {limit}:\n{said}");
                try
                {
                    using var ready = await http.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);
                    if (ready.StatusCode == HttpStatusCode.OK)
                    {
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!Ct.IsCancellationRequested)
                {
                }
            }
        }
        finally
        {
            host.Kill(entireProcessTree: true);
            await host.WaitForExitAsync(CancellationToken.None);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<int> PortAsync()
    {
        var (code, output) = await Processes.RunAsync(new ProcessStartInfo("docker", ["port", _container, "5432/tcp"]), TimeSpan.FromSeconds(30), Ct);
        Assert.True(code == 0, output);
        return int.Parse(output.Trim().Split('\n')[0].Split(':')[^1], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ReadyAsync(string owner)
    {
        for (var deadline = DateTime.UtcNow.AddMinutes(1); ; await Task.Delay(500, Ct))
        {
            try
            {
                await ScalarAsync(owner, "select 1");
                return;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException && DateTime.UtcNow < deadline)
            {
            }
        }
    }

    /// <summary>A new connection as <paramref name="role"/>, never a pooled one an earlier password opened.</summary>
    private static async Task LogsInAsync(int port, string role, string password) =>
        Assert.Equal(role, await ScalarAsync(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = "postgres", Username = role, Password = password, Pooling = false,
        }.ConnectionString, "select current_user::text"));

    private static async Task<object?> ScalarAsync(string connection, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, open);
        return await command.ExecuteScalarAsync(Ct);
    }
}
