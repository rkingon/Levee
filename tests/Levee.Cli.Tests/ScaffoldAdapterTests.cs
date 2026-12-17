namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate adapter</c> writes, built as an app builds it: Levee's projects as packages would bring them,
/// Levee's generator and analyzers, and the scaffold's own <c>.editorconfig</c> under warnings as errors. It builds, its
/// behaviour test runs red until the vendor's answer is mapped, and a rerun keeps the mapping.
/// </summary>
[Collection(nameof(LeveeProjectsBuilt))]
public sealed class ScaffoldAdapterTests : IDisposable
{
    // Its real path: MSBuild resolves the stand-in's absolute references to Levee's projects across a linked temp folder (macOS's /var) one way, and relative paths another.
    private readonly string _dir = Real(Directory.CreateTempSubdirectory("levee-scaffold-").FullName);

    internal static string Real(string path)
    {
        var real = Path.GetPathRoot(path)!;
        foreach (var part in path[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, part);
            if (new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                real = target.FullName;
            }
        }
        return real;
    }

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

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

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, path))!);
        File.WriteAllText(Path.Combine(_dir, path), text);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_dir, path));

    internal const int Timeout = 35 * 60_000;

    // The CLI's calls (each builds the Application and Adapter projects, Debug, and evaluates the Test project), four red
    // runs then the green one (each a build and a test run). The first of each configuration compiles what the rest reuse.
    internal static Steps Plan() => new(Timeout, ("pack", TimeSpan.FromMinutes(4)),
        ("levee", TimeSpan.FromMinutes(4)), ("levee", TimeSpan.FromMinutes(1.5)), ("levee", TimeSpan.FromMinutes(1.5)),
        ("build", TimeSpan.FromMinutes(4)), ("test", TimeSpan.FromMinutes(1)), ("build", TimeSpan.FromMinutes(1.5)), ("test", TimeSpan.FromMinutes(1)),
        ("build", TimeSpan.FromMinutes(1.5)), ("test", TimeSpan.FromMinutes(1)),
        ("levee", TimeSpan.FromMinutes(1.5)), ("build", TimeSpan.FromMinutes(1.5)), ("test", TimeSpan.FromMinutes(1)));

    internal const int ActingTimeout = 25 * 60_000;

    // The CLI's call, then the red run and, once the answer's mapped, the green one.
    internal static Steps ActingPlan() => new(ActingTimeout, ("pack", TimeSpan.FromMinutes(4)), ("levee", TimeSpan.FromMinutes(4)),
        ("build", TimeSpan.FromMinutes(4)), ("test", TimeSpan.FromMinutes(1)), ("build", TimeSpan.FromMinutes(1.5)), ("test", TimeSpan.FromMinutes(1)));

    private Steps _steps = Plan();

    private string _tested = "AcmeRatesTests";

    // In process, under a deadline its builds honour: a stalled one is killed, and the cancellation names it and what it said.
    private async Task<(int Code, string Output)> Levee(params string[] args)
    {
        var limit = _steps.Next("levee");
        var ct = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var command = $"dotnet levee {string.Join(' ', args)}";
        try
        {
            // The grace catches a stall in the CLI's own code, which no process's kill ends.
            var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, _dir, ct: deadline.Token).WaitAsync(limit + TimeSpan.FromSeconds(30), ct);
            return (code, output.ToString() + error);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            Assert.Fail($"{command} didn't finish within {limit}: {e.Message}");
            throw;
        }
        catch (TimeoutException)
        {
            Assert.Fail($"{command} didn't finish within {limit}, stalled in the CLI itself rather than a process it ran. What it said:\n{output}{error}");
            throw;
        }
    }

    // Each build or test run within its own time, so a hang fails with what was said, not a stuck job.
    private Task<(int Code, string Output)> Dotnet(string step, params string[] args) => Processes.DotnetAsync(_dir, args, _steps.Next(step), TestContext.Current.CancellationToken);

    private Task<(int Code, string Output)> Build() => Dotnet("build", "build", "App.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers");

    private Task<(int Code, string Output)> RunTests() =>
        Dotnet("test", Path.Combine(_dir, "tests", "App.Tests", "bin", Configuration, "net10.0", "App.Tests.dll"), "-class", $"App.Tests.{_tested}");

    /// <summary>The scaffold's shape, with Levee's projects for its packages: a port, an Adapter project, a Host that composes, a Test project.</summary>
    private void App()
    {
        var repo = RepoRoot();
        File.Copy(Path.Combine(repo, "global.json"), Path.Combine(_dir, "global.json"));
        Write("Directory.Build.props", $"""<Project><Import Project="{repo}/tests/Directory.Build.props" /></Project>""");
        Write("Directory.Build.targets", $"""<Project><Import Project="{repo}/tests/Directory.Build.targets" /></Project>""");
        Write("Directory.Packages.props", $"""<Project><Import Project="{repo}/Directory.Packages.props" /></Project>""");
        Write(".editorconfig", NewApp.Templates("App", global::Levee.Cli.Cli.Version, packageSource: null)[".editorconfig"]);
        Write("App.slnx", """
            <Solution>
              <Project Path="src/App.Application/App.Application.csproj" />
              <Project Path="src/App.Adapters/App.Adapters.csproj" />
              <Project Path="src/App.Host/App.Host.csproj" />
              <Project Path="tests/App.Tests/App.Tests.csproj" />
            </Solution>
            """);
        Write("src/App.Application/App.Application.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>Application</LeveeRole></PropertyGroup>
              <ItemGroup><ProjectReference Include="{repo}/src/Levee/Levee.csproj" /></ItemGroup>
            </Project>
            """);
        // A second port, chosen by a setting the test doesn't set: the test composes the app's ports, and resolves only its own.
        Write("src/App.Application/Ports.cs", """
            using Levee;

            namespace App.Application;

            public sealed record Zip3(string Value);

            public sealed record ShippingRate(decimal Cost);

            [Port(SelectedBy = "Providers:ShippingRates")]
            public interface IShippingRates
            {
                Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct);
            }

            [Port(SelectedBy = "Providers:Rates")]
            public interface IRates
            {
                Task<Result<decimal>> RateAsync(CancellationToken ct);
            }

            [Port(SelectedBy = "Providers:Keys")]
            public interface IKeys
            {
                Task<Result<Dictionary<string, int>.KeyCollection>> KeysAsync(CancellationToken ct);
            }
            """);
        Write("src/App.Adapters/App.Adapters.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>Adapter</LeveeRole></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../App.Application/App.Application.csproj" />
                <ProjectReference Include="{repo}/src/Levee.Http/Levee.Http.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("src/App.Adapters/Rates.cs", """
            using App.Application;
            using Levee;

            namespace App.Adapters;

            [Adapter("fixed")]
            internal sealed class FixedRates : IRates
            {
                public Task<Result<decimal>> RateAsync(CancellationToken ct) => Task.FromResult<Result<decimal>>(0.05m);
            }
            """);
        Write("src/App.Host/App.Host.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup>
              <ItemGroup><ProjectReference Include="../App.Adapters/App.Adapters.csproj" /></ItemGroup>
            </Project>
            """);
        Write("src/App.Host/Program.cs", """
            using Levee.Generated;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddLeveeOperations(builder.Configuration, options => { });
            await builder.Build().RunAsync();

            """);
        Write("src/App.Host/appsettings.json", "{\n  \"Providers\": {\n    \"Rates\": \"fixed\"\n  }\n}\n");
        // Levee.Testing as the scaffold's package reference would bring it, so it adds none of its own.
        Write("tests/App.Tests/App.Tests.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>PipelineTest</LeveeRole></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../../src/App.Application/App.Application.csproj" />
                <ProjectReference Include="{repo}/src/Levee.Testing/Levee.Testing.csproj" />
              </ItemGroup>
            </Project>
            """);
    }

    private void Edit(string path, string from, string to)
    {
        var text = Read(path);
        Assert.Contains(from, text, StringComparison.Ordinal);
        Write(path, text.Replace(from, to, StringComparison.Ordinal));
    }

    private async Task<string> RedAsync()
    {
        var build = await Build();
        Assert.True(build.Code == 0, build.Output);
        var red = await RunTests();
        Assert.NotEqual(0, red.Code);
        return red.Output;
    }

    [Fact(Timeout = Timeout)]
    public async Task The_scaffold_builds_and_its_behaviour_test_is_red_until_the_mapping_is_written()
    {
        // Its builds write Levee's projects' outputs, which the other scaffold tests' pack reads.
        await LeveePackages.PackedAsync(_steps.Next("pack"), TestContext.Current.CancellationToken);
        App();
        var program = Read("src/App.Host/Program.cs");
        string[] generate = ["generate", "adapter", "AcmeRates", "--port", "IShippingRates", "--transport", "http", "--acts", "reads"];

        var preview = await Levee(generate);
        Assert.True(preview.Code == 0, preview.Output);
        Assert.False(File.Exists(Path.Combine(_dir, "src", "App.Adapters", "AcmeRates.cs")));
        var written = await Levee([.. generate, "--write"]);
        Assert.True(written.Code == 0, written.Output);
        // A port whose type is nested in a generic one builds too.
        var keys = await Levee("generate", "adapter", "AcmeKeys", "--port", "IKeys", "--transport", "http", "--acts", "reads", "--write");
        Assert.True(keys.Code == 0, keys.Output);

        // Red, each step, until what only the vendor and the product know is written: the value the answer means,
        Assert.Contains("Write the ShippingRate AcmeRates's answer above means.", await RedAsync(), StringComparison.Ordinal);
        Edit("tests/App.Tests/AcmeRatesTests.cs", """_wire.AnswersJson(HttpStatusCode.OK, "{}");""", "_wire.AnswersJson(HttpStatusCode.OK, \"\"\"{\"cost\":1250}\"\"\");");
        Edit("tests/App.Tests/AcmeRatesTests.cs", """ShippingRate expected = Unwritten<ShippingRate>("the ShippingRate AcmeRates's answer above means");""", "ShippingRate expected = new(1250m);");
        // the mapping,
        Assert.Contains("AcmeRates's answer isn't mapped into ShippingRate yet.", await RedAsync(), StringComparison.Ordinal);
        Edit("src/App.Adapters/AcmeRates.cs", "internal sealed record AcmeRatesFindResponse();", "internal sealed record AcmeRatesFindResponse(decimal Cost);");
        Edit("src/App.Adapters/AcmeRates.cs", """
            .Bind<ShippingRate>(answer =>
                        Error.Unavailable(LeveeErrors.NotImplemented, "AcmeRates's answer isn't mapped into ShippingRate yet."));
            """, ".Map(answer => new ShippingRate(0m));");
        // and a mapping that's right, not merely one that succeeds.
        Assert.Contains("Assert.Equal() Failure", await RedAsync(), StringComparison.Ordinal);
        Edit("src/App.Adapters/AcmeRates.cs", "new ShippingRate(0m)", "new ShippingRate(answer.Cost)");

        var adapter = Read("src/App.Adapters/AcmeRates.cs");
        var rerun = await Levee([.. generate, "--write"]);
        Assert.Contains("  keep    src/App.Adapters/AcmeRates.cs", rerun.Output, StringComparison.Ordinal);
        Assert.Equal(adapter, Read("src/App.Adapters/AcmeRates.cs"));
        // The Host composes, and its registration reaches the setup: no write touched the Host.
        Assert.Equal(program, Read("src/App.Host/Program.cs"));

        var build = await Build();
        Assert.True(build.Code == 0, build.Output);
        var green = await RunTests();
        Assert.True(green.Code == 0, green.Output);
    }

    [Theory(Timeout = ActingTimeout)]
    [InlineData("idempotently", "ILetters", "AcmeLetters", false)]
    [InlineData("bykey", "ICharges", "AcmeCharges", false)]
    [InlineData("once", "ILetters", "AcmePost", true)]
    public async Task An_action_that_acts_is_scaffolded_keyed_on_the_ports_send_id_and_tested_inside_an_operation(string acts, string port, string vendor, bool billed)
    {
        _steps = ActingPlan();
        _tested = $"{vendor}Tests";
        await LeveePackages.PackedAsync(_steps.Next("pack"), TestContext.Current.CancellationToken);
        App();
        // The port alone beside IRates, whose adapter the app has: a Host composes only ports with one (LEVEE107). A Guid send id
        // as well as a string, each forwarded as the port hands it (LEVEE130) into its key (LEVEE023).
        Write("src/App.Application/Ports.cs", $$"""
            using Levee;

            namespace App.Application;

            public sealed record Receipt(string Id);

            [Port(SelectedBy = "Providers:Rates")]
            public interface IRates
            {
                Task<Result<decimal>> RateAsync(CancellationToken ct);
            }

            [Port(SelectedBy = "Providers:Sends")]
            public interface {{port}}
            {
                {{(port == "ICharges"
                    ? "Task<Result<Receipt>> ChargeAsync(decimal amount, [SendId] Guid sendId, CancellationToken ct);"
                    : "Task<Result<Receipt>> SendAsync(string recipient, [SendId] string sendId, CancellationToken ct);")}}
            }
            """);

        var written = await Levee(["generate", "adapter", vendor, "--port", port, "--transport", "http", "--acts", acts, .. billed ? ["--billed"] : Array.Empty<string>(), "--write"]);
        Assert.True(written.Code == 0, written.Output);

        Assert.Contains($"Write the Receipt {vendor}'s answer above means.", await RedAsync(), StringComparison.Ordinal);
        Edit($"tests/App.Tests/{vendor}Tests.cs", "\"{}\")", "\"\"\"{\"id\":\"r-1\"}\"\"\")");
        Edit($"tests/App.Tests/{vendor}Tests.cs", $"Unwritten<Receipt>(\"the Receipt {vendor}'s answer above means\")", "new(\"r-1\")");
        var response = acts == "bykey" ? "Charge" : "Send";
        Edit($"src/App.Adapters/{vendor}.cs", $"internal sealed record {vendor}{response}Response();", $"internal sealed record {vendor}{response}Response(string Id);");
        Edit($"src/App.Adapters/{vendor}.cs", $"""
            .Bind<Receipt>(answer =>
                        Error.Unavailable(LeveeErrors.NotImplemented, "{vendor}'s answer isn't mapped into Receipt yet."));
            """, ".Map(answer => new Receipt(answer.Id));");

        var build = await Build();
        Assert.True(build.Code == 0, build.Output);
        var green = await RunTests();
        Assert.True(green.Code == 0, green.Output);
    }
}
