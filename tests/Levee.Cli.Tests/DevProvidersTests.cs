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

        var chosen = Dev.Providers(Flags("--off", "acme", "--record", "zip_lookup", "--scenario", "zip_lookup=slow"), [host, site], _ => null);

        Assert.Equal("acme=off;zip_lookup=record;zip_lookup:scenario=slow".Split(';').Order(StringComparer.Ordinal),
            chosen.Written().Split(';').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_provider_no_host_the_run_starts_declares_refuses_the_run_naming_those_that_are()
    {
        var (host, site) = App();

        var refused = Assert.Throws<CliException>(() => Dev.Providers(Flags("--off", "zip_lookpu"), [host, site], _ => null));

        Assert.Contains("zip_lookpu: no Host this run starts in Development declares it", refused.Message, StringComparison.Ordinal);
        Assert.Contains("acme, zip_lookup", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_provider_declared_only_by_a_host_run_in_another_environment_refuses_the_run()
    {
        var (host, site) = App();

        Assert.Throws<CliException>(() => Dev.Providers(Flags("--real", "acme"), [host, site], name => name == Dev.AspNetCoreEnvironment ? "Staging" : null));
    }

    [Theory]
    [InlineData("--off", "acme", "--real", "acme")]
    [InlineData("--off", "acme", "--scenario", "acme=slow")]
    [InlineData("--scenario", "acme", "--scenario", "acme")]
    public void Two_ways_for_one_provider_are_refused(params string[] flags)
    {
        var (host, site) = App();

        Assert.Throws<CliException>(() => Dev.Providers(Flags(flags), [host, site], _ => null));
    }

    [Fact]
    public void No_choice_writes_nothing_but_every_host_in_development_is_handed_the_recordings()
    {
        var (host, site) = App();
        var none = Dev.Providers(Flags(), [host, site], _ => null);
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
        var chosen = Dev.Providers(Flags("--off", "acme"), [host, site], _ => null);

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
    public void A_provider_named_by_a_constant_is_declared_and_one_commented_away_isnt()
    {
        var (host, site) = App();
        File.WriteAllText(Path.Combine(_dir, "App.Adapters", "Billing.cs"), """
            internal static class Names
            {
                public const string Billing = "billing";
            }

            [Provider(Names.Billing)]
            internal sealed class BillingApi;

            // [Provider("ghost")]
            /* [Provider("phantom")] */
            internal sealed class Retired
            {
                private const string Said = "// [Provider(\"kept\")] is a string, not a comment";
            }
            """);

        var declared = Dev.Declared([host.Project]);

        Assert.Equal(["acme", "billing", "zip_lookup"], declared.Order(StringComparer.Ordinal));
        Assert.Throws<CliException>(() => Dev.Providers(Flags("--off", "ghost"), [host, site], _ => null));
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
