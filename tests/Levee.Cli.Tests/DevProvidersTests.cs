
namespace Levee.Cli.Tests;

/// <summary>
/// A run's choices for its providers (<c>--real</c>, <c>--off</c>, <c>--record</c>, <c>--scenario</c>): held to a provider a
/// Host the run starts in Development declares, and handed to those Hosts alone, with where the checkout keeps recordings.
/// </summary>
public sealed class DevProvidersTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-providers-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A Host referencing an Adapter project that declares <c>zip_lookup</c> and <c>acme</c>, and a web.</summary>
    private (Dev.Runnable Host, Dev.Runnable Site) App(string? launchSettings = null)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "App.Adapters"));
        File.WriteAllText(Path.Combine(_dir, "App.Adapters", "App.Adapters.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(_dir, "App.Adapters", "Zip.cs"), """
            [Provider("zip_lookup")]
            internal sealed class ZipApi;

            [Levee.Http.Provider( "acme" , Dev = DevUses.Sandbox)]
            internal sealed class AcmeApi;
            """);
        Directory.CreateDirectory(Path.Combine(_dir, "App.Host", "Properties"));
        File.WriteAllText(Path.Combine(_dir, "App.Host", "App.Host.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><ProjectReference Include=\"../App.Adapters/App.Adapters.csproj\" /></ItemGroup></Project>");
        if (launchSettings is not null)
        {
            File.WriteAllText(Path.Combine(_dir, "App.Host", "Properties", "launchSettings.json"), launchSettings);
        }
        Directory.CreateDirectory(Path.Combine(_dir, "App.Site"));
        File.WriteAllText(Path.Combine(_dir, "App.Site", "App.Site.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        return (new Dev.Runnable("Host", Path.Combine(_dir, "App.Host", "App.Host.csproj"), Web: false),
            new Dev.Runnable("Site", Path.Combine(_dir, "App.Site", "App.Site.csproj"), Web: true));
    }

    private static Args Flags(params string[] flags) => Args.Parse(["dev", .. flags]);

    [Fact]
    public void A_runs_choices_are_written_for_the_providers_its_hosts_declare()
    {
        var (host, site) = App();

        var chosen = Dev.Providers(Flags("--off", "acme", "--record", "zip_lookup", "--scenario", "zip_lookup=slow"));
        Dev.Undeclared(chosen, new HashSet<string>(["acme", "zip_lookup"]));

        Assert.Equal("acme=off;zip_lookup=record;zip_lookup:scenario=slow".Split(';').Order(StringComparer.Ordinal),
            chosen.Written().Split(';').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_provider_no_host_the_run_starts_declares_refuses_the_run_naming_those_that_are()
    {
        var refused = Assert.Throws<CliException>(() => Dev.Undeclared(Dev.Providers(Flags("--off", "zip_lookpu")), new HashSet<string>(["acme", "zip_lookup"])));

        Assert.Contains("zip_lookpu: no Host this run starts in Development declares it", refused.Message, StringComparison.Ordinal);
        Assert.Contains("acme, zip_lookup", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_host_the_run_starts_in_development_declares_for_it()
    {
        var (host, site) = App();

        Assert.Equal([host], Dev.Declaring([host, site], _ => null));
        Assert.Empty(Dev.Declaring([host, site], name => name == Dev.AspNetCoreEnvironment ? "Staging" : null));
    }

    [Fact]
    public void What_a_build_declares_is_what_it_compiled()
    {
        // A constant another provider's name shares the last part of, a declaration commented away and one in a string: only the compiled attribute counts.
        var built = Compile("App.Adapters", """
            [assembly: Levee.LeveeRole("Adapter")]

            namespace App.Adapters;

            internal static class Billing { public const string Name = "billing"; }

            internal static class Shipping { public const string Name = "shipping"; }

            [Levee.Http.Provider(Billing.Name)]
            internal sealed class BillingApi;

            // [Levee.Http.Provider("ghost")]
            internal sealed class Retired
            {
                private const string Said = "[Levee.Http.Provider(\"kept\")]";
            }
            """);

        Assert.Equal(["billing"], Dev.DeclaredIn(new CatalogCommand.Build(built, null)));
    }

    [Fact]
    public async Task A_run_choosing_a_provider_its_built_hosts_dont_declare_is_refused_before_it_starts_anything()
    {
        var root = Directory.CreateDirectory(Path.Combine(_dir, "Acme")).FullName;
        File.WriteAllText(Path.Combine(root, "Acme.slnx"), """<Solution><Project Path="Acme.Host/Acme.Host.csproj" /></Solution>""");
        Directory.CreateDirectory(Path.Combine(root, "Acme.Host"));
        File.WriteAllText(Path.Combine(root, "Acme.Host", "Acme.Host.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <LeveeRole>Host</LeveeRole>
              </PropertyGroup>
            </Project>
            """);
        // Its build as --no-build finds it: the Host's assembly where its TargetPath names it, declaring acme.
        Compile("Acme.Host", """
            [assembly: Levee.LeveeRole("Host")]

            namespace Acme.Host;

            [Levee.Http.Provider("acme")]
            internal sealed class AcmeApi;

            internal static class Program { private static void Main() { } }
            """, Path.Combine(root, "Acme.Host", "bin", "Debug", "net10.0"));
        using var error = new StringWriter();
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bounded.CancelAfter(TimeSpan.FromMinutes(2));

        var code = await global::Levee.Cli.Cli.RunAsync(["dev", "--no-build", "--no-database", "--off", "ghost"], TextWriter.Null, error, root, ct: bounded.Token);

        Assert.Equal(1, code);
        Assert.Contains("ghost: no Host this run starts in Development declares it", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Fix: name one of acme", error.ToString(), StringComparison.Ordinal);
    }

    private string Compile(string name, string source, string? into = null) => BuiltAssembly.Compile(into ?? Path.Combine(_dir, "bin"), name, source);

    [Theory]
    [InlineData("--off", "acme", "--real", "acme")]
    [InlineData("--off", "acme", "--scenario", "acme=slow")]
    [InlineData("--scenario", "acme", "--scenario", "acme")]
    public void Two_ways_for_one_provider_are_refused(params string[] flags)
    {
        Assert.Throws<CliException>(() => Dev.Providers(Flags(flags)));
    }

    [Fact]
    public void No_choice_writes_nothing_but_every_host_in_development_is_handed_the_recordings()
    {
        var (host, site) = App();
        var none = Dev.Providers(Flags());
        var start = new System.Diagnostics.ProcessStartInfo();
        start.Environment[DevProviders.Variable] = "stale=off";

        Dev.HandProviders(start, host, _ => null, none, Dev.Recordings(_dir));

        Assert.False(start.Environment.ContainsKey(DevProviders.Variable));
        Assert.Equal(Path.Combine(_dir, ".levee", "recordings"), start.Environment[DevProviders.RecordingsVariable]);
    }

    [Fact]
    public void A_web_and_a_host_in_another_environment_are_handed_none_of_it()
    {
        var (host, site) = App();
        var chosen = Dev.Providers(Flags("--off", "acme"));

        foreach (var (runnable, inherited) in new (Dev.Runnable, Func<string, string?>)[] { (site, _ => null), (host, name => name == Dev.AspNetCoreEnvironment ? "Staging" : null) })
        {
            var start = new System.Diagnostics.ProcessStartInfo();
            start.Environment[DevProviders.Variable] = "stale=off";
            start.Environment[DevProviders.RecordingsVariable] = "/stale";

            Dev.HandProviders(start, runnable, inherited, chosen, Dev.Recordings(_dir));

            Assert.False(start.Environment.ContainsKey(DevProviders.Variable));
            Assert.False(start.Environment.ContainsKey(DevProviders.RecordingsVariable));
        }
    }

    [Fact]
    public void A_launch_profile_that_chooses_providers_is_refused()
    {
        var (host, _) = App("""
            {"profiles":{"Host":{"commandName":"Project","environmentVariables":{"LEVEE_DEV_PROVIDERS":"acme=off"}}}}
            """);

        var refused = Assert.Throws<CliException>(() => Dev.NoProfileHandoff([host]));

        Assert.Contains("LEVEE_DEV_PROVIDERS", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Dev = DevUses.<Way>", refused.Message, StringComparison.Ordinal);
    }
}
