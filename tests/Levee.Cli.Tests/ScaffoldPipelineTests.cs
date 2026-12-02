using System.Xml.Linq;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee new</c> writes, built and tested as the app builds and tests it: on Levee's packages packed from this
/// build, under the scaffold's own warnings as errors. Its pipeline test sends the scaffold's operation through the Host's own
/// composition on Levee.Testing's Postgres, as the app's role (Docker), migrated by its Tool's own owner work.
/// </summary>
[Collection(ScaffoldBuilds.Name)]
public sealed class ScaffoldPipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-new-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 50 * 60_000;

    // Generous for a cold runner, which restores what the machine's cache lacks; a hang fails with what was said, not a stuck job.
    internal static Steps Plan() => new(Timeout,
        ("pack", TimeSpan.FromMinutes(4)), ("build", TimeSpan.FromMinutes(10)), ("pipeline test", TimeSpan.FromMinutes(4)), ("policy test", TimeSpan.FromMinutes(1)),
        ("rebuild", TimeSpan.FromMinutes(4)), ("pipeline test", TimeSpan.FromMinutes(4)), ("policy test", TimeSpan.FromMinutes(1)),
        ("rebuild", TimeSpan.FromMinutes(4)), ("pipeline test", TimeSpan.FromMinutes(4)));

    private readonly Steps _steps = Plan();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }

    private static async Task Edit(string path, string from, string to)
    {
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    private static async Task Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, Ct);
    }

    [Fact(Timeout = Timeout)]
    public async Task The_scaffold_builds_on_Levees_packages_and_its_pipeline_test_passes_fails_on_an_undeclared_code_and_shows_what_threw()
    {
        // A version no restore has seen, valid beside any release's, so no cache holds a stale build of it.
        var version = $"0.0.0-scaffold-{Guid.NewGuid():N}";
        var packages = Path.Combine(_dir, "packages");
        var pack = await Processes.DotnetAsync(RepoRoot(), ["pack", "Levee.slnx", "-c", Configuration, "--no-build", $"-p:Version={version}", "-o", packages, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("pack"), Ct);
        Assert.True(pack.Code == 0, pack.Output);

        using var said = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--tool", "--package-source", packages, "--no-build"], said, said, _dir, ct: TestContext.Current.CancellationToken));
        var app = Path.Combine(_dir, "Acme.Billing");
        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        // Restored into the run's own folder (NUGET_PACKAGES outranks any config), everything else found where the machine's
        // restores already put it.
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var restored = Path.Combine(_dir, "restored");
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);
        // A second web Host the tests see: each has a public Program, so the fixture names its own Host's.
        await Write(Path.Combine(app, "src", "Acme.Billing.Admin", "Acme.Billing.Admin.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <LeveeRole>Host</LeveeRole>
              </PropertyGroup>
            </Project>
            """);
        await Write(Path.Combine(app, "src", "Acme.Billing.Admin", "Program.cs"), "await WebApplication.CreateBuilder(args).Build().RunAsync();\n");
        await Edit(Path.Combine(app, "tests", "Acme.Billing.Tests", "Acme.Billing.Tests.csproj"), """
                <ProjectReference Include="../../src/Acme.Billing.Host/Acme.Billing.Host.csproj" />
            """, """
                <ProjectReference Include="../../src/Acme.Billing.Host/Acme.Billing.Host.csproj" />
                <ProjectReference Include="../../src/Acme.Billing.Admin/Acme.Billing.Admin.csproj" />
                <ProjectReference Include="../../src/Acme.Billing.Tool/Acme.Billing.Tool.csproj" />
            """);
        // The Tool's owner work, internal and on Levee.Oxbow, seen by the tests: the Tool composes the app as the Host and the
        // tests each do, and none of those compositions may be another's.
        await Edit(Path.Combine(app, "src", "Acme.Billing.Tool", "Acme.Billing.Tool.csproj"), """
                <PackageReference Include="Microsoft.Extensions.Hosting" />
            """, """
                <PackageReference Include="Levee.Oxbow" />
                <PackageReference Include="Microsoft.Extensions.Hosting" />
                <InternalsVisibleTo Include="Acme.Billing.Tests" />
            """);
        await Write(Path.Combine(app, "src", "Acme.Billing.Tool", "OwnerWork.cs"), """
            using Acme.Billing.Adapters;
            using Levee.Oxbow;
            using Microsoft.EntityFrameworkCore;
            using Npgsql;

            namespace Acme.Billing.Tool;

            internal static class OwnerWork
            {
                public static async Task MigrateAsync(NpgsqlDataSource owner, CancellationToken ct)
                {
                    await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options))
                    {
                        await db.Database.MigrateAsync(ct);
                    }
                    await using var jobs = owner.CreateCommand(LeveeJobsSchema.Create());
                    await jobs.ExecuteNonQueryAsync(ct);
                }
            }
            """);
        await Write(Path.Combine(app, "src", "Acme.Billing.Tool", "Program.cs"), """
            using Acme.Billing.Tool;
            using Levee.EntityFrameworkCore;
            using Microsoft.Extensions.Hosting;

            var builder = Host.CreateApplicationBuilder(args);
            await using var owner = LeveeDataSource.Create(builder.Configuration, builder.Environment, "owner");
            await OwnerWork.MigrateAsync(owner, CancellationToken.None);
            Console.WriteLine("Migrated.");
            """);
        await Edit(Path.Combine(app, "tests", "Acme.Billing.Tests", "PipelineFixture.cs"), """
                            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                            await db.Database.MigrateAsync(ct);
                        },
            """, """
                            await using var source = Npgsql.NpgsqlDataSource.Create(owner);
                            await Acme.Billing.Tool.OwnerWork.MigrateAsync(source, ct);
                        },
                        JobsSchema = false,
            """);

        var build = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("build"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = restored });
        Assert.True(build.Code == 0, build.Output);
        Assert.True(Directory.Exists(Path.Combine(restored, "levee.testing", version)));
        Assert.False(Directory.Exists(Path.Combine(machine, "levee.testing", version)));

        var results = Path.Combine(_dir, "results.xml");
        var tests = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.Health.PingTests", "-xml", results], _steps.Next("pipeline test"), Ct);
        Assert.True(tests.Code == 0, tests.Output);
        // Ran and passed: a test not run (explicit, skipped) exits 0 too.
        var ran = Assert.Single(XDocument.Load(results).Descendants("test"));
        Assert.Equal(("Ping_answers_with_the_platforms_time_through_the_pipeline_as_the_apps_role", "Pass"),
            ((string?)ran.Attribute("method"), (string?)ran.Attribute("result")));

        var policy = Path.Combine(_dir, "policy.xml");
        var granted = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.AccessPolicyTests", "-xml", policy], _steps.Next("policy test"), Ct);
        Assert.True(granted.Code == 0, granted.Output);
        Assert.Equal(5, XDocument.Load(policy).Descendants("test").Count(t => (string?)t.Attribute("result") == "Pass"));

        // The policy is the app's, so no rule sees a member's grant lose its tenant comparison: its own tests do.
        await Edit(Path.Combine(app, "src", "Acme.Billing.Host", "AccessPolicy.cs"),
            "request.Scope is { Platform: false, Key: { } tenant } && tenant == member.Tenant", "request.Scope is { Platform: false, Key: not null }");
        // A code health.ping doesn't declare, through a helper LEVEE110 doesn't follow: the build passes it, and the
        // fixture's RefuseUndeclaredErrors fails the test, naming it, where production would only log it.
        await Write(Path.Combine(app, "src", "Acme.Billing.Application", "Health", "PingHandler.cs"), """
            using Levee;
            using Acme.Billing.Contracts.Health;

            namespace Acme.Billing.Application.Health;

            internal static class Closed
            {
                public static Error Now() => Error.Conflict("health.closed", "Closed for the night.");
            }

            internal sealed class PingHandler : IOperationHandler<Ping, Pong>
            {
                public Task<Result<Pong>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<Pong>>(Closed.Now());
            }
            """);
        var rebuild = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("rebuild"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = restored });
        Assert.True(rebuild.Code == 0, rebuild.Output);
        var refused = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.Health.PingTests"], _steps.Next("pipeline test"), Ct);
        Assert.NotEqual(0, refused.Code);
        Assert.Contains("health.ping failed with 'health.closed', which it doesn't declare", refused.Output, StringComparison.Ordinal);
        var ungranted = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.AccessPolicyTests", "-xml", policy], _steps.Next("policy test"), Ct);
        Assert.NotEqual(0, ungranted.Code);
        Assert.Equal(["A_member_is_refused_another_tenants_scope"], XDocument.Load(policy).Descendants("test").Where(t => (string?)t.Attribute("result") == "Fail")
            .Select(t => (string?)t.Attribute("method")));

        // A handler that throws is answered internal, as a client sees it; what threw is in the failing test's output.
        await Write(Path.Combine(app, "src", "Acme.Billing.Application", "Health", "PingHandler.cs"), """
            using Levee;
            using Acme.Billing.Contracts.Health;

            namespace Acme.Billing.Application.Health;

            internal sealed class PingHandler : IOperationHandler<Ping, Pong>
            {
                public Task<Result<Pong>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) =>
                    throw new InvalidOperationException("The platform's clock is unset.");
            }
            """);
        var rethrow = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("rebuild"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = restored });
        Assert.True(rethrow.Code == 0, rethrow.Output);
        var threw = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.Tests", "bin", Configuration, "net10.0", "Acme.Billing.Tests.dll"),
            "-class", "Acme.Billing.Tests.Health.PingTests"], _steps.Next("pipeline test"), Ct);
        Assert.NotEqual(0, threw.Code);
        Assert.Contains("Something went wrong on our side.", threw.Output, StringComparison.Ordinal);
        Assert.Contains("fail: Levee.Dispatcher: health.ping failed unexpectedly", threw.Output, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: The platform's clock is unset.", threw.Output, StringComparison.Ordinal);
    }
}

/// <summary>Tests that build Levee's own projects, or pack them, run one at a time: each reads and writes their outputs.</summary>
[CollectionDefinition(Name)]
public sealed class ScaffoldBuilds
{
    public const string Name = "Scaffold builds";
}
