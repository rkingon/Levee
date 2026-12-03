using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>
/// What dev runs a web with, as MSBuild sees it: every environment variable is a property of the builds its watch runs,
/// so none dev sets may name one MSBuild or the SDK reads (Platform, the CPU's, built a web into bin/http:/localhost:5100),
/// and a web built with them lands where it always does.
/// </summary>
public sealed class DevEnvironmentTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-env-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // What a build is for and where it goes: a variable of one of these names changes both, and says nothing.
    private static readonly string[] Steering =
    [
        "Platform", "PlatformName", "PlatformTarget", "Configuration", "TargetFramework", "TargetFrameworks", "RuntimeIdentifier", "OutDir",
        "OutputPath", "BaseOutputPath", "IntermediateOutputPath", "BaseIntermediateOutputPath", "AssemblyName", "RootNamespace", "Version",
        "DefineConstants", "SolutionDir", "ProjectDir", "UseArtifactsOutput", "ArtifactsPath",
    ];

    /// <summary>What dev's command for a web sets that it doesn't inherit.</summary>
    private static Dictionary<string, string> Set()
    {
        var host = new Dev.Runnable("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);
        var site = new Dev.Runnable("Site", "/app/src/Acme.Site/Acme.Site.csproj", Web: true);
        var ports = DevPorts.Assign([host, site], new Dictionary<string, int>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null);
        var web = Dev.Commands([host, site], ports, "/app", _ => null)[1].Start;
        return web.Environment
            .Where(v => v.Value is not null && Environment.GetEnvironmentVariable(v.Key) != v.Value)
            .ToDictionary(v => v.Key, v => v.Value!, StringComparer.Ordinal);
    }

    [Fact]
    public void Dev_gives_a_web_the_Hosts_url_under_Levees_name_and_sets_nothing_named_as_what_steers_a_build()
    {
        var set = Set();

        Assert.Equal("http://localhost:5100", set[Dev.PlatformVariable]);
        // MSBuild's property names ignore case, and its own (MSBuildProjectFile, MSBuildExtensionsPath...) are all MSBuild's.
        Assert.DoesNotContain(set.Keys, name => Steering.Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Dev_has_every_app_log_that_it_listens_whatever_its_settings_quiet()
    {
        // A variable is read over the app's appsettings, so this level is the one it runs with.
        Assert.Equal("Information", Set()[Dev.LifetimeVariable]);
        Assert.Equal("Logging:LogLevel:Microsoft.Hosting.Lifetime", Dev.LifetimeVariable.Replace("__", ":", StringComparison.Ordinal));
    }

    private string Web()
    {
        var project = Path.Combine(_dir, "Site", "Site.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_dir, "Site", "Program.cs"), "WebApplication.CreateBuilder(args).Build().Run();");
        return project;
    }

    private static async Task<JsonElement> Evaluated(string project, IEnumerable<string> names, IReadOnlyDictionary<string, string> set, params string[] unset)
    {
        var start = Child.Dotnet(["msbuild", project, "-nologo", .. Child.NoNodeReuse, .. names.Select(n => $"-getProperty:{n}"), "-getProperty:OutputPath"], environment: set);
        foreach (var name in unset)
        {
            start.Environment.Remove(name);
        }
        var (code, output) = await Processes.RunAsync(start, TimeSpan.FromMinutes(2), Ct);
        Assert.True(code == 0, output);
        return JsonDocument.Parse(output[output.IndexOf('{', StringComparison.Ordinal)..]).RootElement.GetProperty("Properties").Clone();
    }

    [Fact(Timeout = 5 * 60_000)]
    public async Task No_variable_dev_sets_is_a_property_msbuild_or_the_sdk_defines_and_a_web_built_with_them_lands_in_its_usual_bin()
    {
        var project = Web();
        var set = Set();
        // A Host that doesn't listen is given its generic host's environment instead.
        string[] names = [.. set.Keys.Union(Dev.Variables(new Dev.Runnable("Worker", "/app/src/Acme.Worker/Acme.Worker.csproj", Web: false, Listens: false), _ => null).Keys)];

        // Evaluated without them, a property of each name is empty: nothing MSBuild or a web's SDK reads is called that.
        var unsetProperties = await Evaluated(project, names, new Dictionary<string, string>(), names);
        Assert.Contains(Dev.DotnetEnvironment, names);
        Assert.All(names, name => Assert.Equal("", unsetProperties.GetProperty(name).GetString()));

        var built = await Processes.RunAsync(Child.Dotnet(["build", project, "-nologo", "-v:q", .. Child.NoBuildServers], environment: set), TimeSpan.FromMinutes(3), Ct);

        Assert.True(built.Code == 0, built.Output);
        Assert.True(File.Exists(Path.Combine(_dir, "Site", "bin", "Debug", "net10.0", "Site.dll")), built.Output);
        Assert.Equal(["Debug"], Directory.GetDirectories(Path.Combine(_dir, "Site", "bin")).Select(Path.GetFileName));
    }

    [Fact(Timeout = 2 * 60_000)]
    public async Task The_name_dev_once_gave_it_moves_the_build()
    {
        var project = Web();

        var steered = await Evaluated(project, ["PlatformName"], new Dictionary<string, string> { ["Platform"] = "http://localhost:5100" });

        Assert.Equal("http://localhost:5100", steered.GetProperty("PlatformName").GetString());
        Assert.StartsWith(Path.Combine("bin", "http:"), steered.GetProperty("OutputPath").GetString()!.Replace('\\', Path.DirectorySeparatorChar), StringComparison.Ordinal);
    }
}
