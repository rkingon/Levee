using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate adapter</c> writes, built as an app builds it: Levee's projects as packages would bring them,
/// Levee's generator and analyzers, and the scaffold's own <c>.editorconfig</c> under warnings as errors. It builds, its
/// behaviour test runs red until the vendor's answer is mapped, and a rerun keeps the mapping.
/// </summary>
public sealed class ScaffoldAdapterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-scaffold-").FullName;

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

    private async Task<(int Code, string Output)> Levee(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, _dir);
        return (code, output.ToString() + error);
    }

    private async Task<(int Code, string Output)> Dotnet(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _dir };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await errors);
    }

    private Task<(int Code, string Output)> Build() => Dotnet("build", "App.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false");

    private Task<(int Code, string Output)> RunTests() => Dotnet(Path.Combine(_dir, "tests", "App.Tests", "bin", Configuration, "net10.0", "App.Tests.dll"));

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

            public sealed record HomePrice(decimal Median);

            [Port(SelectedBy = "Providers:HomePrices")]
            public interface IHomePrices
            {
                Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct);
            }

            [Port(SelectedBy = "Providers:Rates")]
            public interface IRates
            {
                Task<Result<decimal>> RateAsync(CancellationToken ct);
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
            builder.Services.AddLeveeOperations(builder.Configuration);
            await builder.Build().RunAsync();

            """);
        Write("src/App.Host/appsettings.json", "{\n  \"Providers\": {\n    \"Rates\": \"fixed\"\n  }\n}\n");
        Write("tests/App.Tests/App.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><LeveeRole>Test</LeveeRole></PropertyGroup>
              <ItemGroup><ProjectReference Include="../../src/App.Application/App.Application.csproj" /></ItemGroup>
            </Project>
            """);
    }

    [Fact]
    public async Task The_scaffold_builds_and_its_behaviour_test_is_red_until_the_mapping_is_written()
    {
        App();
        string[] generate = ["generate", "adapter", "AcmePrices", "--port", "IHomePrices", "--transport", "http", "--acts", "reads"];

        var preview = await Levee(generate);
        Assert.True(preview.Code == 0, preview.Output);
        Assert.False(File.Exists(Path.Combine(_dir, "src", "App.Adapters", "AcmePrices.cs")));
        var written = await Levee([.. generate, "--write"]);
        Assert.True(written.Code == 0, written.Output);

        var build = await Build();
        Assert.True(build.Code == 0, build.Output);
        var red = await RunTests();
        Assert.NotEqual(0, red.Code);
        Assert.Contains("AcmePrices's answer isn't mapped into HomePrice yet.", red.Output, StringComparison.Ordinal);

        // What's left: Acme's record, the mapping into the app's type, and the answer the test fakes.
        var adapter = Read("src/App.Adapters/AcmePrices.cs")
            .Replace("internal sealed record AcmePricesFindResponse();", "internal sealed record AcmePricesFindResponse(decimal Median);", StringComparison.Ordinal)
            .Replace("""
                .Bind<HomePrice>(answer =>
                            Error.Unavailable(LeveeErrors.NotImplemented, "AcmePrices's answer isn't mapped into HomePrice yet."));
                """, ".Map(answer => new HomePrice(answer.Median));", StringComparison.Ordinal);
        Assert.Contains(".Map(answer => new HomePrice(answer.Median));", adapter, StringComparison.Ordinal);
        Write("src/App.Adapters/AcmePrices.cs", adapter);
        Write("tests/App.Tests/AcmePricesTests.cs", Read("tests/App.Tests/AcmePricesTests.cs")
            .Replace("""_acmePrices.Answers(HttpStatusCode.OK, "{}");""", "_acmePrices.Answers(HttpStatusCode.OK, \"\"\"{\"median\":412000}\"\"\");", StringComparison.Ordinal));

        var rerun = await Levee([.. generate, "--write"]);
        Assert.Contains("  keep    src/App.Adapters/AcmePrices.cs", rerun.Output, StringComparison.Ordinal);
        Assert.Equal(adapter, Read("src/App.Adapters/AcmePrices.cs"));

        build = await Build();
        Assert.True(build.Code == 0, build.Output);
        var green = await RunTests();
        Assert.True(green.Code == 0, green.Output);
    }
}
