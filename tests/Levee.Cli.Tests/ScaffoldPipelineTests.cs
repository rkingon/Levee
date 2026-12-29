using System.Xml.Linq;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee new</c> writes, built and tested as the app builds and tests it: on Levee's packages packed from this
/// build, under the scaffold's own warnings as errors, with the Host as its root and with a Composition project. Its pipeline
/// tests send the scaffold's operation through the Host's own composition on Levee.Testing's Postgres, as the app's role
/// (Docker), migrated by its Tool's own owner work, and a member's job through a membership the owner granted.
/// </summary>
public sealed class ScaffoldPipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-new-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 55 * 60_000;

    // Generous for a cold runner, which restores what the machine's cache lacks; a hang fails with what was said, not a stuck job.
    internal static Steps Plan() => new(Timeout,
        ("pack", TimeSpan.FromMinutes(4)), ("build", TimeSpan.FromMinutes(10)), ("email tests", TimeSpan.FromMinutes(1)), ("pipeline test", TimeSpan.FromMinutes(4)), ("member test", TimeSpan.FromMinutes(4)),
        ("policy test", TimeSpan.FromMinutes(1)),
        ("rebuild", TimeSpan.FromMinutes(4)), ("pipeline test", TimeSpan.FromMinutes(4)), ("policy test", TimeSpan.FromMinutes(1)),
        ("rebuild", TimeSpan.FromMinutes(4)), ("pipeline test", TimeSpan.FromMinutes(4)));

    private readonly Steps _steps = Plan();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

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

    [Theory(Timeout = Timeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_scaffold_builds_on_Levees_packages_and_its_pipeline_test_passes_fails_on_an_undeclared_code_and_shows_what_threw(bool composition)
    {
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);

        using var said = new StringWriter();
        // With a Composition, API access too: the module composed, its leads written by the generated fixture after the modules.
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--tool", .. composition ? ["--composition", "--api-access"] : Array.Empty<string>(),
            "--package-source", packages, "--no-build"], said, said, _dir, ct: TestContext.Current.CancellationToken));
        var app = Path.Combine(_dir, "Acme.Billing");
        Assert.True(await global::Levee.Cli.Cli.RunAsync(["generate", "emails"], said, said, app, ct: Ct) == 0, said.ToString());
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
        await Edit(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "Acme.Billing.PipelineTests.csproj"), """
                <ProjectReference Include="../../src/Acme.Billing.Host/Acme.Billing.Host.csproj" />
            """, """
                <ProjectReference Include="../../src/Acme.Billing.Host/Acme.Billing.Host.csproj" />
                <ProjectReference Include="../../src/Acme.Billing.Admin/Acme.Billing.Admin.csproj" />
                <ProjectReference Include="../../src/Acme.Billing.Tool/Acme.Billing.Tool.csproj" />
            """);
        // The Tool's owner work, internal, seen by the tests: the Tool composes the app as the Host and the tests each do, and
        // none of those compositions may be another's.
        await Edit(Path.Combine(app, "src", "Acme.Billing.Tool", "Acme.Billing.Tool.csproj"), """
                <PackageReference Include="Microsoft.Extensions.Hosting" />
            """, """
                <PackageReference Include="Microsoft.Extensions.Hosting" />
                <InternalsVisibleTo Include="Acme.Billing.PipelineTests" />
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
        await Edit(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "PipelineFixture.cs"), """
                            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                            await db.Database.MigrateAsync(ct);
                        },
            """, """
                            await using var source = Npgsql.NpgsqlDataSource.Create(owner);
                            await Acme.Billing.Tool.OwnerWork.MigrateAsync(source, ct);
                        },
                        JobsSchema = false,
            """);

        await Greetings(app, composition ? "Composition" : "Host");
        await CredentialTables(app, apiAccess: composition);

        var build = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("build"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = restored });
        Assert.True(build.Code == 0, build.Output);
        Assert.True(Directory.Exists(Path.Combine(restored, "levee.testing", version)));
        Assert.False(Directory.Exists(Path.Combine(machine, "levee.testing", version)));

        var emails = Path.Combine(_dir, "emails.xml");
        var accepted = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.UnitTests", "bin", Configuration, "net10.0", "Acme.Billing.UnitTests.dll"),
            "-class", "Acme.Billing.UnitTests.Emails.EmailTests", "-xml", emails], _steps.Next("email tests"), Ct);
        Assert.True(accepted.Code == 0, accepted.Output);
        Assert.Equal(["Pass", "Pass"], XDocument.Load(emails).Descendants("test").Select(t => (string?)t.Attribute("result")));

        var results = Path.Combine(_dir, "results.xml");
        var tests = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.Health.PingTests", "-xml", results], _steps.Next("pipeline test"), Ct);
        Assert.True(tests.Code == 0, tests.Output);
        // Ran and passed: a test not run (explicit, skipped) exits 0 too.
        var ran = Assert.Single(XDocument.Load(results).Descendants("test"));
        Assert.Equal(("Ping_answers_with_the_platforms_time_through_the_pipeline_as_the_apps_role", "Pass"),
            ((string?)ran.Attribute("method"), (string?)ran.Attribute("result")));

        // A member's write in a tenant the owner made them a member of, the job it enqueues run as that member; refused in
        // another tenant, and where their role doesn't grant the access.
        var members = Path.Combine(_dir, "members.xml");
        var member = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.Greetings.GreetLaterTests", "-class", "Acme.Billing.PipelineTests.JobPrincipalsTests",
            "-class", "Acme.Billing.PipelineTests.CredentialTablesTests", "-xml", members], _steps.Next("member test"), Ct);
        Assert.True(member.Code == 0, member.Output);
        Assert.Equal(4, XDocument.Load(members).Descendants("test").Count(t => (string?)t.Attribute("result") == "Pass"));

        var policy = Path.Combine(_dir, "policy.xml");
        var granted = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.AccessPolicyTests", "-xml", policy], _steps.Next("policy test"), Ct);
        Assert.True(granted.Code == 0, granted.Output);
        Assert.Equal(6, XDocument.Load(policy).Descendants("test").Count(t => (string?)t.Attribute("result") == "Pass"));
        if (composition)
        {
            return;
        }

        // The policy is the app's, so no rule sees an owner's grant reach past where a role is checked: its own tests do.
        await Edit(Path.Combine(app, "src", "Acme.Billing.Host", "AccessPolicy.cs"),
            "(\"owner\", Member) when (request.Scope.Key ?? request.Scope.Parent) is not null && request.Operation.Joins == Join.None => null", "(\"owner\", Member) => null");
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
        var refused = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.Health.PingTests"], _steps.Next("pipeline test"), Ct);
        Assert.NotEqual(0, refused.Code);
        Assert.Contains("health.ping failed with 'health.closed', which it doesn't declare", refused.Output, StringComparison.Ordinal);
        var ungranted = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.AccessPolicyTests", "-xml", policy], _steps.Next("policy test"), Ct);
        Assert.NotEqual(0, ungranted.Code);
        Assert.Equal(["An_owners_work_is_granted_only_where_the_database_checks_their_role"], XDocument.Load(policy).Descendants("test").Where(t => (string?)t.Attribute("result") == "Fail")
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
        var threw = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "bin", Configuration, "net10.0", "Acme.Billing.PipelineTests.dll"),
            "-class", "Acme.Billing.PipelineTests.Health.PingTests"], _steps.Next("pipeline test"), Ct);
        Assert.NotEqual(0, threw.Code);
        Assert.Contains("Something went wrong on our side.", threw.Output, StringComparison.Ordinal);
        Assert.Contains("fail: Levee.Dispatcher: health.ping failed unexpectedly", threw.Output, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: The platform's clock is unset.", threw.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// A member's operation that enqueues one of theirs as a job, an owner's, and their pipeline test: a membership granted as the
    /// owner, the job run as the member JobPrincipals restores (as no one, the policy or Levee would refuse it).
    /// </summary>
    private static async Task Greetings(string app, string composes)
    {
        await Write(Path.Combine(app, "src", "Acme.Billing.Contracts", "Greetings", "Greetings.cs"), """
            using Levee;

            namespace Acme.Billing.Contracts.Greetings;

            [Operation("greetings.later", "member", Summary = "Greets a tenant's member later.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record GreetLater(string Tenant) : IOperation<long>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }

            [Operation("greetings.send", "member", Summary = "Greets a tenant's member.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
            public sealed record Greet(string Tenant) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }

            [Operation("greetings.close", "owner", Summary = "Closes a tenant's greetings.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record CloseGreetings(string Tenant) : IOperation<Unit>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """);
        await Write(Path.Combine(app, "src", "Acme.Billing.Application", "Greetings", "Handlers.cs"), """
            using Levee;
            using Acme.Billing.Contracts.Greetings;

            namespace Acme.Billing.Application.Greetings;

            internal sealed class GreetLaterHandler(IJobs jobs) : IOperationHandler<GreetLater, long>
            {
                public async Task<Result<long>> HandleAsync(GreetLater operation, OperationContext context, CancellationToken ct)
                {
                    var queued = await jobs.EnqueueAsync(new Greet(operation.Tenant), null, ct);
                    return queued.IsSuccess ? queued.Value.JobId : queued.Error!;
                }
            }

            internal sealed class GreetHandler : IOperationHandler<Greet, Unit>
            {
                public Task<Result<Unit>> HandleAsync(Greet operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
            }

            internal sealed class CloseGreetingsHandler : IOperationHandler<CloseGreetings, Unit>
            {
                public Task<Result<Unit>> HandleAsync(CloseGreetings operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
            }
            """);
        await Write(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "Greetings", "GreetLaterTests.cs"), $$"""
            using Levee;
            using Microsoft.Extensions.DependencyInjection;
            using Npgsql;
            using Acme.Billing.Contracts.Greetings;
            using Acme.Billing.{{composes}};

            namespace Acme.Billing.PipelineTests.Greetings;

            public sealed class GreetLaterTests(PipelineFixture pipeline)
            {
                private static CancellationToken Ct => TestContext.Current.CancellationToken;

                [Fact]
                public async Task A_members_job_runs_as_that_member_in_their_tenant_and_nowhere_else()
                {
                    var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
                    var (acme, globex) = ($"acme-{Guid.NewGuid():N}", $"globex-{Guid.NewGuid():N}");
                    var ada = new Member($"ada-{Guid.NewGuid():N}");
                    await pipeline.MemberAsync(acme, ada.Subject, "member");

                    var queued = await dispatcher.SendAsync(new GreetLater(acme), ada, Ct);
                    var elsewhere = await dispatcher.SendAsync(new GreetLater(globex), ada, Ct);
                    var closed = await dispatcher.SendAsync(new CloseGreetings(acme), ada, Ct);
                    var greeted = await dispatcher.SendAsync(new Greet(acme), ada, Ct);

                    Assert.True(queued.IsSuccess, queued.Error?.Message);
                    Assert.Equal("scope.member", elsewhere.Error?.Code);
                    Assert.Equal("scope.role", closed.Error?.Code);
                    Assert.True(greeted.IsSuccess, greeted.Error?.Message);
                    await using var owner = new NpgsqlConnection(pipeline.Owner);
                    await owner.OpenAsync(Ct);
                    var state = "";
                    for (var deadline = DateTime.UtcNow.AddSeconds(60); state is not ("completed" or "cancelled" or "discarded") && DateTime.UtcNow < deadline; await Task.Delay(100, Ct))
                    {
                        await using var read = new NpgsqlCommand($"select state::text from oxbow_job where id = {queued.Value}", owner);
                        state = (string?)await read.ExecuteScalarAsync(Ct) ?? "";
                    }
                    Assert.Equal("completed", state);
                }
            }
            """);
    }

    /// <summary>
    /// What the generated fixture made of credentials, as the owner reads it: with API access, its module installed and the app's
    /// leads written after it; without, no credential table at all, the leads' entry point never called.
    /// </summary>
    private static Task CredentialTables(string app, bool apiAccess) =>
        Write(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "CredentialTablesTests.cs"), $$"""
            using Npgsql;

            namespace Acme.Billing.PipelineTests;

            public sealed class CredentialTablesTests(PipelineFixture pipeline)
            {
                [Fact]
                public async Task The_database_holds_the_credentials_the_app_composes()
                {
                    var ct = TestContext.Current.CancellationToken;
                    await using var owner = new NpgsqlConnection(pipeline.Owner);
                    await owner.OpenAsync(ct);
                    // A statement naming a table that isn't there fails as it's planned: each shape asks only what it may name.
                    await using var read = new NpgsqlCommand({{(apiAccess ? ApiAccessRead : CoreRead)}}, owner);
                    Assert.Equal("{{(apiAccess ? "5 acmebilling_,acmebillingc_,acmebillingk_" : "true")}}", (string?)await read.ExecuteScalarAsync(ct));
                }
            }
            """);

    private const string ApiAccessRead = """
        "select (select version from levee_module where name = 'api_access') || ' ' || (select string_agg(lead, ',' order by lead) from levee_credential_lead)"
        """;

    private const string CoreRead = """
        "select (to_regclass('levee_api_key') is null and to_regclass('levee_registered_client') is null and to_regclass('levee_credential_lead') is null and not exists (select from levee_module))::text"
        """;
}
