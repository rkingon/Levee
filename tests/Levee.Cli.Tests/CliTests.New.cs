namespace Levee.Cli.Tests;

public sealed partial class CliTests
{
    [Fact]
    public async Task New_writes_a_project_per_role_on_this_version_of_Levee()
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--no-build");

        Assert.Equal((0, ""), (code, error));
        foreach (var (project, role) in new[]
        {
            ("src/Acme.Billing.Contracts/Acme.Billing.Contracts.csproj", "Contracts"),
            ("src/Acme.Billing.Domain/Acme.Billing.Domain.csproj", "Domain"),
            ("src/Acme.Billing.Application/Acme.Billing.Application.csproj", "Application"),
            ("src/Acme.Billing.Adapters/Acme.Billing.Adapters.csproj", "Adapter"),
            ("src/Acme.Billing.Host/Acme.Billing.Host.csproj", "Host"),
            ("tests/Acme.Billing.Tests/Acme.Billing.Tests.csproj", "Test"),
        })
        {
            Assert.Contains($"<LeveeRole>{role}</LeveeRole>", Read("Acme.Billing", project), StringComparison.Ordinal);
        }
        Assert.Contains($"""<PackageVersion Include="Levee" Version="{Levee.Cli.Cli.Version}" />""", Read("Acme.Billing", "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.Contains($"\"version\": \"{Levee.Cli.Cli.Version}\"", Read("Acme.Billing", ".config", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "Acme.Billing", "nuget.config")));
        // LEVEE113: the policy decides by scope from the start.
        Assert.Contains("request.Scope.Key", Read("Acme.Billing", "src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        // A process that works no queue only enqueues: the scaffold's own Host runs the jobs it inserts.
        var program = Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs");
        Assert.Contains("""AddLeveeOxbow(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), o => o.Queues["default"] = new QueueOptions""", program, StringComparison.Ordinal);
        // Every data source from the settings, over verified TLS outside Development (LEVEE040): none from a connection string.
        Assert.Contains("""builder.Services.AddSingleton(_ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "app"));""", program, StringComparison.Ordinal);
        Assert.DoesNotContain("NpgsqlDataSource.Create", program, StringComparison.Ordinal);
        Assert.Contains("\"Postgres\": {", Read("Acme.Billing", "src", "Acme.Billing.Host", "appsettings.json"), StringComparison.Ordinal);
        // Telemetry with nothing to write: Levee's, Oxbow's and the request's, exported once an endpoint is named.
        foreach (var wired in new[] { "AddSource(LeveeTelemetry.ActivitySourceName, \"Oxbow\").AddAspNetCoreInstrumentation()",
            "AddMeter(LeveeTelemetry.MeterName, \"Oxbow\").AddAspNetCoreInstrumentation()", "builder.Configuration[\"OTEL_EXPORTER_OTLP_ENDPOINT\"]", "telemetry.UseOtlpExporter();" })
        {
            Assert.Contains(wired, program, StringComparison.Ordinal);
        }
        Assert.Contains("""<PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" />""", Read("Acme.Billing", "src", "Acme.Billing.Host", "Acme.Billing.Host.csproj"), StringComparison.Ordinal);
        // A pointer to the brief, which the pinned tool prints, so the app's guidance moves with the tool and not apart from it.
        var agents = Read("Acme.Billing", "AGENTS.md");
        foreach (var said in new[] { "run `dotnet levee brief`", "`dotnet levee docs <page>#<heading>`", "src/Acme.Billing.Host/AccessPolicy.cs", "src/Acme.Billing.Host/catalog.json",
            "tests/Acme.Billing.Tests/PipelineFixture.cs" })
        {
            Assert.Contains(said, agents, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("IJobs.EnqueueAsync", agents, StringComparison.Ordinal);
        Assert.DoesNotContain("llms-full.txt", agents, StringComparison.Ordinal);
        // The pipeline's tests are on Levee.Testing: with nothing scaffolded on it, alpha.5's trials built a container fixture of their own.
        Assert.Contains("""<PackageReference Include="Levee.Testing" />""", Read("Acme.Billing", "tests", "Acme.Billing.Tests", "Acme.Billing.Tests.csproj"), StringComparison.Ordinal);
        var fixture = Read("Acme.Billing", "tests", "Acme.Billing.Tests", "PipelineFixture.cs");
        Assert.Contains("await LeveePostgres.StartAsync(", fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgreSqlBuilder", fixture, StringComparison.Ordinal);
        Assert.Contains("foreach (var (key, value) in _postgres.Settings)", fixture, StringComparison.Ordinal);
        // Published from the start (ScaffoldCatalogTests proves it's what the build serves).
        Assert.Equal("health.ping", Assert.Single(CatalogFile.Parse(Read("Acme.Billing", "src", "Acme.Billing.Host", "catalog.json"), "catalog.json").Operations).Name);
    }

    [Fact]
    public async Task New_refuses_a_bad_name_and_a_directory_in_use()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Taken"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "Taken", "keep.txt"), "mine", TestContext.Current.CancellationToken);

        var badName = await Run(_dir, "new", "acme");
        var inUse = await Run(_dir, "new", "Taken");

        Assert.Equal((1, 1), (badName.Code, inUse.Code));
        Assert.Contains("Fix: PascalCase", badName.Error, StringComparison.Ordinal);
        Assert.Contains("isn't empty; nothing was written. Fix: name another app, or pass --output", inUse.Error, StringComparison.Ordinal);
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(_dir, "Taken")));
        Assert.Equal([Path.Combine(_dir, "Taken")], Directory.GetFileSystemEntries(_dir));
    }
}
