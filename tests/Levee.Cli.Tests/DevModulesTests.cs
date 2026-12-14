namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee dev</c> reads of the modules a Host composes, from the Host's own build: an app whose context project
/// references the tally, its Composition composing it, and its Host, built as dev builds them.
/// </summary>
public sealed class DevModulesTests : IDisposable
{
    private readonly string _dir = ScaffoldAdapterTests.Real(Directory.CreateTempSubdirectory("levee-dev-modules-").FullName);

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

    private string Project(string name, string role, string sdk, string references, string code)
    {
        var repo = RepoRoot();
        var beside = AppContext.BaseDirectory;
        var directory = Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
        var project = Path.Combine(directory, $"{name}.csproj");
        File.WriteAllText(project, $"""
            <Project Sdk="{sdk}">
              <Import Project="{repo}/src/Levee/build/Levee.props" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole>
                <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <FrameworkReference Include="Microsoft.AspNetCore.App" Condition="'{sdk}' == 'Microsoft.NET.Sdk'" />
                <Reference Include="Levee" HintPath="{Path.Combine(beside, "Levee.dll")}" />
                <Reference Include="Levee.EntityFrameworkCore" HintPath="{Path.Combine(beside, "Levee.EntityFrameworkCore.dll")}" />
                <Reference Include="Microsoft.EntityFrameworkCore" HintPath="{Path.Combine(beside, "Microsoft.EntityFrameworkCore.dll")}" />
                <Reference Include="Levee.Oxbow" HintPath="{Path.Combine(beside, "brief", "Levee.Oxbow.dll")}" />
                <Reference Include="Oxbow" HintPath="{Path.Combine(beside, "Oxbow.dll")}" />
                <Reference Include="Levee.Fixtures.Tally" HintPath="{Path.Combine(beside, "tally", "Levee.Fixtures.Tally.dll")}" />
                <Analyzer Include="{Path.Combine(beside, "generator", "Levee.Analyzers.dll")}" />
                {references}
              </ItemGroup>
              <Import Project="{repo}/src/Levee/build/Levee.targets" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(directory, "Code.cs"), code);
        return project;
    }

    [Fact]
    public async Task Dev_reads_the_modules_a_Host_composes_from_its_build()
    {
        Project("Acme.Adapters", "Adapter", "Microsoft.NET.Sdk", "", "namespace Acme.Adapters;\npublic sealed class AcmeDb : Microsoft.EntityFrameworkCore.DbContext { }");
        Project("Acme.Composition", "Composition", "Microsoft.NET.Sdk", """<ProjectReference Include="../Acme.Adapters/Acme.Adapters.csproj" />""",
            "namespace Acme.Composition;\ninternal static class Nothing { }");
        var host = Project("Acme.Host", "Host", "Microsoft.NET.Sdk.Web", """<ProjectReference Include="../Acme.Composition/Acme.Composition.csproj" />""", """
            using Levee.Generated;
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Build().Run();
            """);

        // As dev builds the app: its configuration, the one dev then reads each Host's build in.
        var built = await Processes.DotnetAsync(_dir, ["build", host, "-nologo", "-v:q", "-nodeReuse:false"], TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);
        Assert.True(built.Code == 0, built.Output);

        var modules = await DevModules.ReadAsync([host], TestContext.Current.CancellationToken);

        Assert.Equal([new DevDatabase.ComposedModule("tally", 2)], modules);
    }
}
