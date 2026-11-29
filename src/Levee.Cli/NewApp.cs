using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee new</c>: an app with one project per role, every one referencing Levee (so its rules run everywhere),
/// one platform operation end to end, an access policy that refuses what it doesn't know, the tool pinned, and its catalog
/// written from the start as a placeholder, so its first contract change is already one <c>check</c> asks it to publish.
/// </summary>
internal static partial class NewApp
{
    public const string Command = "new";

    public static void Write(Args args, string workingDirectory, TextWriter output)
    {
        var name = args.Positional(0, "the app's name");
        if (!AppName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't an app name: PascalCase, dotted if you like (Acme.Billing).");
        }
        var root = Path.GetFullPath(args.Option("output") ?? Path.Combine(workingDirectory, name));
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new CliException($"{root} isn't empty.");
        }

        var files = Templates(name, Cli.Version, args.Option("package-source"))
            .ToDictionary(f => Path.Combine(root, f.Key.Replace('/', Path.DirectorySeparatorChar)), f => f.Value);
        Files.WriteNew(files, output);
        output.WriteLine($"""

            {name} is ready. Next:
              cd {Path.GetRelativePath(workingDirectory, root)}
              dotnet tool restore && dotnet build
              dotnet levee check                 # Levee's rules, and the build's catalog against the published src/{name}.Host/catalog.json
              dotnet levee db schema --jobs      # the owner's DDL; then each table's: dotnet levee db isolate <table> <column> (or share <table>)
              dotnet levee db grants <app_role> --jobs
            """);
    }

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*(\\.[A-Z][A-Za-z0-9]*)*$")]
    private static partial Regex AppName();

    internal static Dictionary<string, string> Templates(string name, string version, string? packageSource)
    {
        var files = new Dictionary<string, string>
        {
            [$"{name}.slnx"] = $$"""
                <Solution>
                  <Folder Name="/src/">
                    <Project Path="src/{{name}}.Contracts/{{name}}.Contracts.csproj" />
                    <Project Path="src/{{name}}.Domain/{{name}}.Domain.csproj" />
                    <Project Path="src/{{name}}.Application/{{name}}.Application.csproj" />
                    <Project Path="src/{{name}}.Adapters/{{name}}.Adapters.csproj" />
                    <Project Path="src/{{name}}.Host/{{name}}.Host.csproj" />
                  </Folder>
                  <Folder Name="/tests/">
                    <Project Path="tests/{{name}}.Tests/{{name}}.Tests.csproj" />
                  </Folder>
                </Solution>

                """,
            ["Directory.Build.props"] = """
                <Project>
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <LangVersion>latest</LangVersion>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                    <AnalysisLevel>latest-recommended</AnalysisLevel>
                    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <!-- In every project, directly: Levee's analyzers don't flow through project references. -->
                    <PackageReference Include="Levee" />
                  </ItemGroup>
                </Project>

                """,
            ["Directory.Packages.props"] = $$"""
                <Project>
                  <ItemGroup>
                    <!-- Levee's packages and tool move together. -->
                    <PackageVersion Include="Levee" Version="{{version}}" />
                    <PackageVersion Include="Levee.EntityFrameworkCore" Version="{{version}}" />
                    <PackageVersion Include="Levee.Oxbow" Version="{{version}}" />
                    <PackageVersion Include="Levee.AspNetCore" Version="{{version}}" />
                    <PackageVersion Include="Levee.Testing" Version="{{version}}" />
                    <PackageVersion Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.4" />
                    <PackageVersion Include="OpenTelemetry.Extensions.Hosting" Version="1.21.0" />
                    <PackageVersion Include="OpenTelemetry.Instrumentation.AspNetCore" Version="1.21.0" />
                    <PackageVersion Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" Version="1.21.0" />

                    <PackageVersion Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.15" />
                    <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
                    <PackageVersion Include="xunit.v3" Version="3.2.2" />
                    <PackageVersion Include="xunit.runner.visualstudio" Version="3.1.5" />
                  </ItemGroup>
                </Project>

                """,
            [".config/dotnet-tools.json"] = $$"""
                {
                  "version": 1,
                  "isRoot": true,
                  "tools": {
                    "levee.cli": {
                      "version": "{{version}}",
                      "commands": ["dotnet-levee"],
                      "rollForward": false
                    }
                  }
                }

                """,
            [".editorconfig"] = """
                root = true

                [*]
                charset = utf-8
                end_of_line = lf
                insert_final_newline = true
                indent_style = space
                indent_size = 4
                trim_trailing_whitespace = true

                [*.{json,props,targets,csproj,slnx}]
                indent_size = 2

                [*.cs]
                csharp_style_namespace_declarations = file_scoped:warning

                [src/**/Migrations/**.cs]
                # dotnet ef's style, not the app's, so its output builds as written. Levee's rules still hold here.
                generated_code = true

                [tests/**.cs]
                # Test names read as sentences, and xunit needs public classes.
                dotnet_diagnostic.CA1707.severity = none
                dotnet_diagnostic.CA1515.severity = none

                """,
            [".gitignore"] = """
                bin/
                obj/
                TestResults/
                *.user
                .vs/
                .idea/
                .DS_Store

                """,
            ["AGENTS.md"] = $$"""
                # {{name}}

                A Levee app: the platform is a catalog of operations, and every call goes through one pipeline. Wrong code
                fails the build (LEVEE rules) or fails at the database; fix the code, never the rule.

                **Before designing anything, run `dotnet levee brief`.** It prints each need an app meets (an edit two people
                make, work after a commit, a nightly run, a live screen, ...) with the shape Levee has for it and its doc,
                then every rule's fix. It's read from the pinned tool, so it's the brief of the Levee this app is on: a need
                it doesn't list has no shape in Levee, so name it as a gap rather than build one. Levee {{version}}'s docs, as
                one markdown file: {{Brief.Site}}llms-full.txt.

                - **This app's own:** the access policy is `src/{{name}}.Host/AccessPolicy.cs`; the published catalog is
                  `src/{{name}}.Host/catalog.json`, which `dotnet levee diff` (and `check`) holds the build to; the pipeline's
                  tests share `tests/{{name}}.Tests/PipelineFixture.cs`, the Host on Postgres migrated as its owner migrates it.
                - **Levee is pinned** at {{version}}, the tool (`.config/dotnet-tools.json`) and the packages
                  (`Directory.Packages.props`) alike: move them together, to a version named exactly
                  (`dotnet tool update Levee.Cli --version <version>`), and the brief moves with them. Just after a
                  release, `--prerelease` can still resolve the version before it, from NuGet's local cache:
                  `dotnet nuget locals http-cache --clear`.

                """,

            [$"src/{name}.Contracts/{name}.Contracts.csproj"] = Project("Contracts"),
            [$"src/{name}.Contracts/Health/Ping.cs"] = $$"""
                using Levee;

                namespace {{name}}.Contracts.Health;

                public sealed record Pong(DateTimeOffset At);

                [Operation("health.ping", "anyone", Summary = "Answers with the platform's time.", Unscoped = true)]
                public sealed record Ping : IOperation<Pong>;

                """,

            [$"src/{name}.Domain/{name}.Domain.csproj"] = Project("Domain"),

            [$"src/{name}.Application/{name}.Application.csproj"] = Project("Application", references: [$"../{name}.Contracts/{name}.Contracts.csproj", $"../{name}.Domain/{name}.Domain.csproj"]),
            [$"src/{name}.Application/Health/PingHandler.cs"] = $$"""
                using Levee;
                using {{name}}.Contracts.Health;

                namespace {{name}}.Application.Health;

                internal sealed class PingHandler : IOperationHandler<Ping, Pong>
                {
                    public Task<Result<Pong>> HandleAsync(Ping operation, OperationContext context, CancellationToken ct) =>
                        Task.FromResult<Result<Pong>>(new Pong(context.Now));
                }

                """,

            [$"src/{name}.Adapters/{name}.Adapters.csproj"] = Project("Adapter", references: [$"../{name}.Application/{name}.Application.csproj"],
                packages: ["Levee.EntityFrameworkCore"]),
            [$"src/{name}.Adapters/AppDbContext.cs"] = $$"""
                using Levee.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore;

                namespace {{name}}.Adapters;

                /// <summary>Each operation's unit of work: one instance per operation, one transaction, committed by the pipeline.</summary>
                public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
                {
                    /// <summary>Every aggregate root's version is Postgres's xmin, so overlapping edits of one aggregate can't both commit.</summary>
                    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
                }

                """,

            [$"src/{name}.Host/{name}.Host.csproj"] = Project("Host", sdk: "Microsoft.NET.Sdk.Web", references: [$"../{name}.Adapters/{name}.Adapters.csproj"],
                packages: ["Levee.Oxbow", "Levee.AspNetCore", "OpenTelemetry.Extensions.Hosting", "OpenTelemetry.Instrumentation.AspNetCore", "OpenTelemetry.Exporter.OpenTelemetryProtocol"]),
            [$"src/{name}.Host/Program.cs"] = $$"""
                using Levee;
                using Levee.AspNetCore;
                using Levee.EntityFrameworkCore;
                using Levee.Generated;
                using Levee.Oxbow;
                using Microsoft.EntityFrameworkCore;
                using Npgsql;
                using OpenTelemetry;
                using OpenTelemetry.Metrics;
                using OpenTelemetry.Trace;
                using Oxbow;
                using {{name}}.Adapters;
                using {{name}}.Host;

                var builder = WebApplication.CreateBuilder(args);
                var postgres = builder.Configuration.GetConnectionString("Postgres")
                    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required: the app's role, which owns nothing and doesn't bypass row-level security.");

                builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres));
                builder.Services.AddDbContext<AppDbContext>((services, options) => options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
                builder.Services.AddLeveeOperations(builder.Configuration);
                builder.Services.AddLeveePostgres<AppDbContext>();
                // Works the default queue: a process that works none only enqueues, and runs none of its jobs.
                builder.Services.AddLeveeOxbow(o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 }).AddLeveeJobs();
                builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>();
                // Levee's spans and metric, Oxbow's and ASP.NET Core's; exported over OTLP to OTEL_EXPORTER_OTLP_ENDPOINT (Aspire's
                // dashboard, the product's collector) when it's set. A request's span names its route, never a value in its path.
                var telemetry = builder.Services.AddOpenTelemetry()
                    .WithTracing(t => t.AddSource(LeveeTelemetry.ActivitySourceName, "Oxbow").AddAspNetCoreInstrumentation())
                    .WithMetrics(m => m.AddMeter(LeveeTelemetry.MeterName, "Oxbow").AddAspNetCoreInstrumentation());
                if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
                {
                    telemetry.UseOtlpExporter();
                }

                var app = builder.Build();
                app.MapLeveeOperations(Authentication.Principal);
                app.Run();

                """,
            [$"src/{name}.Host/Entry.cs"] = $$"""
                namespace {{name}}.Host;

                /// <summary>The Host, for a test's <c>WebApplicationFactory&lt;Entry&gt;</c>: every web app's top-level <c>Program</c> is public and unnamespaced, so a second Host's would be ambiguous.</summary>
                public sealed class Entry;

                """,
            [$"src/{name}.Host/AccessPolicy.cs"] = $$"""
                using Levee;

                namespace {{name}}.Host;

                /// <summary>Who a request runs as. Replace with the app's authentication; until then, everyone is anonymous.</summary>
                internal static class Authentication
                {
                    // Levee's own: the dispatcher answers it 401 for what needs a caller (its own scope, every tenant's).
                    public static Principal? Principal(HttpContext http) => new AnonymousPrincipal();
                }

                /// <summary>
                /// The app's authorization: who may act, and in which scope. Refuses every access it doesn't know, so a new one is
                /// closed until it's written here. A tenant's operation grants a caller whose own tenant is request.Scope.Key.
                /// </summary>
                [Refuses("access.unconfigured")]
                internal sealed class AccessPolicy : IAccessPolicy
                {
                    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                        ValueTask.FromResult(request.Operation.Access switch
                        {
                            // Anyone may call what's in no one's scope: it sees no tenant's rows. The platform's scope (every tenant's)
                            // is an operator's, and no caller here belongs to a tenant yet.
                            "anyone" when request.Scope is { Unscoped: true, Key: null } => null,
                            var access => Error.Forbidden("access.unconfigured", $"Nothing grants '{access}' here yet: write it in AccessPolicy."),
                        });
                }

                """,
            [$"src/{name}.Host/{CatalogFile.Name}"] = Placeholders[^1](name),
            [$"src/{name}.Host/appsettings.json"] = """
                {
                  "ConnectionStrings": {
                    "Postgres": ""
                  },
                  "Logging": {
                    "LogLevel": {
                      "Default": "Information",
                      "Microsoft.AspNetCore": "Warning"
                    }
                  }
                }

                """,

            [$"tests/{name}.Tests/{name}.Tests.csproj"] = Project("Test", references: [$"../../src/{name}.Host/{name}.Host.csproj"],
                packages: ["Levee.Testing", "Microsoft.AspNetCore.Mvc.Testing", "Microsoft.NET.Test.Sdk", "xunit.v3", "xunit.runner.visualstudio"], test: true),
            [$"tests/{name}.Tests/PipelineFixture.cs"] = $$"""
                using Levee.Testing;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Mvc.Testing;
                using Microsoft.EntityFrameworkCore;
                using {{name}}.Adapters;
                using {{name}}.Host;

                namespace {{name}}.Tests;

                /// <summary>
                /// The Host as production composes it, on Postgres as production has it: migrated by the owner, the way the app's
                /// Tool migrates it, and connected as the app's own role, held to row-level security. One for every pipeline test
                /// (<c>[Collection(PipelineFixture.Name)]</c>), so a run starts one container and one Host, not one per class: each
                /// test keeps to a tenant of its own instead of a database of its own.
                /// </summary>
                public sealed class PipelineFixture : IAsyncLifetime
                {
                    public const string Name = "Pipeline";

                    private readonly WebApplicationFactory<Entry> _app = new();
                    private LeveePostgres? _postgres;

                    public WebApplicationFactory<Entry> Host { get; private set; } = null!;

                    public async ValueTask InitializeAsync()
                    {
                        _postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
                        {
                            Migrate = async (owner, ct) =>
                            {
                                await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
                                await db.Database.MigrateAsync(ct);
                            },
                            // The Host works Oxbow's queue, so it doesn't start without Oxbow's tables.
                            Jobs = true,
                        }, TestContext.Current.CancellationToken);
                        Host = _app.WithWebHostBuilder(host => host.UseSetting("ConnectionStrings:Postgres", _postgres.App));
                    }

                    public async ValueTask DisposeAsync()
                    {
                        // Host with it: a factory disposes the ones it made.
                        await _app.DisposeAsync();
                        if (_postgres is not null)
                        {
                            await _postgres.DisposeAsync();
                        }
                    }
                }

                [CollectionDefinition(PipelineFixture.Name)]
                public sealed class Pipeline : ICollectionFixture<PipelineFixture>;

                """,
            [$"tests/{name}.Tests/Health/PingTests.cs"] = $$"""
                using Levee;
                using Microsoft.Extensions.DependencyInjection;
                using {{name}}.Contracts.Health;

                namespace {{name}}.Tests.Health;

                [Collection(PipelineFixture.Name)]
                public sealed class PingTests(PipelineFixture pipeline)
                {
                    [Fact]
                    public async Task Ping_answers_with_the_platforms_time_through_the_pipeline_as_the_apps_role()
                    {
                        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
                        var before = DateTimeOffset.UtcNow;

                        var pong = await dispatcher.SendAsync(new Ping(), new AnonymousPrincipal(), TestContext.Current.CancellationToken);

                        Assert.True(pong.IsSuccess, pong.Error?.Message);
                        // The operation's time is kept to Postgres's microseconds.
                        Assert.InRange(pong.Value.At, before.AddMicroseconds(-1), DateTimeOffset.UtcNow);
                    }
                }

                """,
            [$"tests/{name}.Tests/CatalogTests.cs"] = $$"""
                using Levee.Generated;

                namespace {{name}}.Tests;

                public sealed class CatalogTests
                {
                    [Fact]
                    public void Every_operation_says_what_it_does() =>
                        Assert.All(LeveeComposition.Catalog.All, o => Assert.False(string.IsNullOrWhiteSpace(o.Summary), $"{o.Name} has no summary."));
                }

                """,
        };
        if (packageSource is not null)
        {
            files["nuget.config"] = $$"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <add key="levee" value="{{packageSource}}" />
                  </packageSources>
                </configuration>

                """;
        }
        return files;
    }

    /// <summary>
    /// The catalog each release's scaffold wrote for its app, oldest first; the last is the one <c>new</c> writes, and
    /// ScaffoldCatalogTests proves it's what the scaffold's build serves. An app scaffolded by any release may still hold its
    /// own, so one is added here when the scaffold's catalog changes, never replaced.
    /// </summary>
    internal static readonly IReadOnlyList<Func<string, string>> Placeholders =
    [
        // 0.0.1-alpha.4
        name => $$"""
            [
              {
                "name": "health.ping",
                "access": "anyone",
                "effects": "read",
                "idempotency": "safe",
                "platform": false,
                "scope": "unscoped",
                "internal": false,
                "streams": false,
                "handled": true,
                "summary": "Answers with the platform's time.",
                "type": "{{name}}.Contracts.Health.Ping",
                "result": "{{name}}.Contracts.Health.Pong",
                "replayable": true,
                "errors": [],
                "refusals": [
                  "access.unconfigured"
                ],
                "types": {
                  "{{name}}.Contracts.Health.Ping": {
                    "kind": "record",
                    "members": []
                  },
                  "{{name}}.Contracts.Health.Pong": {
                    "kind": "record",
                    "members": [
                      {
                        "name": "at",
                        "type": "DateTimeOffset"
                      }
                    ]
                  }
                }
              }
            ]

            """,
    ];

    /// <summary>
    /// Whether the catalog is exactly one a release's scaffold wrote: a placeholder no client or job was built on, so the
    /// app's first catalog replaces it rather than changing a published one. Read from its text, so one written in a
    /// catalog format since changed is still known.
    /// </summary>
    internal static bool Scaffolded(string text) =>
        PingType().Match(text) is { Success: true } ping
        && Placeholders.Any(p => Files.Lf(p(ping.Groups[1].Value)) == Files.Lf(text));

    [GeneratedRegex("""
        "type": "([^"]+)\.Contracts\.Health\.Ping"
        """)]
    private static partial Regex PingType();

    private static string Project(string role, string sdk = "Microsoft.NET.Sdk", string[]? references = null, string[]? packages = null, bool test = false)
    {
        var items = (references ?? []).Select(r => $"""    <ProjectReference Include="{r}" />""")
            .Concat((packages ?? []).Select(p => $"""    <PackageReference Include="{p}" />"""))
            .ToList();
        var properties = test ? $"""
                <LeveeRole>{role}</LeveeRole>
                <OutputType>Exe</OutputType>
            """ : $"""
                <LeveeRole>{role}</LeveeRole>
            """;
        var itemGroup = items.Count == 0 ? "" : $"""
              <ItemGroup>
            {string.Join("\n", items)}
              </ItemGroup>

            """;
        var usings = test ? """
              <ItemGroup>
                <Using Include="Xunit" />
              </ItemGroup>

            """ : "";
        return $"""
            <Project Sdk="{sdk}">
              <PropertyGroup>
            {properties}
              </PropertyGroup>
            {itemGroup}{usings}</Project>

            """;
    }
}
