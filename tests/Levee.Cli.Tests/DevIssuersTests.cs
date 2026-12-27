namespace Levee.Cli.Tests;

/// <summary>
/// A Host's https and its issuer as dev serves them: <c>--port Name=https:NNNN</c>, an issuer pinned on this machine moved to
/// the port dev gave its scheme, and <c>--public-url</c>, a tunnel's, its issuer and every web's authority.
/// </summary>
public sealed class DevIssuersTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-issuers-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly Dev.Handoff Collector = new("http://127.0.0.1:5999/", "t0ken", "l1");

    private string Project(string name, string? launchSettings = null)
    {
        var project = Path.Combine(_dir, name, $"{name}.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, name, "Properties"));
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        if (launchSettings is not null)
        {
            File.WriteAllText(Path.Combine(_dir, name, "Properties", "launchSettings.json"), launchSettings);
        }
        return project;
    }

    private static IReadOnlyList<DevPorts.Launched>? Pinned(string project) =>
        project.EndsWith("Host.csproj", StringComparison.Ordinal) ? [new DevPorts.Launched("http", 5442), new DevPorts.Launched("https", 5443)] : null;

    private static (string, string)? Issuer(string? value) => value is null ? null : (value, "appsettings.Development.json");

    [Fact]
    public void A_port_flag_names_https_and_a_project_has_one_of_each_at_most()
    {
        var host = new Dev.Runnable("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);

        var flags = DevPorts.Flags(["Host=https:5445", "Host=5444"], [host]);

        Assert.Equal(["http://localhost:5444", "https://localhost:5445"], flags[host.Project].Select(l => l.Url));
        Assert.Contains("two https ports", Assert.Throws<CliException>(() => DevPorts.Flags(["Host=https:5445", "Host=https:5446"], [host])).Message, StringComparison.Ordinal);
        Assert.Contains("https:5443 for https", Assert.Throws<CliException>(() => DevPorts.Flags(["Host=ftp:5445"], [host])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Host_flagged_https_alone_listens_on_https_in_place_of_its_launch_profile_and_a_taken_one_names_the_https_fix()
    {
        var host = new Dev.Runnable("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);

        var ports = DevPorts.Assign([host], DevPorts.Flags(["Host=https:5445"], [host]), Pinned, new Dictionary<string, int>(), _ => true, _ => null);
        var taken = Assert.Throws<CliException>(() => DevPorts.Assign([host], DevPorts.Flags(["Host=https:5445"], [host]), Pinned, new Dictionary<string, int>(),
            port => port != 5445, _ => "Acme.Host (pid 1)"));

        Assert.Equal(["https://localhost:5445"], ports[0].Urls);
        Assert.Equal(DevPorts.Source.Flag, ports[0].Source);
        Assert.Contains("(--port Host=https:5445)", taken.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev --port Host=https:NNNN", taken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_issuer_pinned_on_this_machine_follows_the_port_dev_serves_its_scheme_at_and_every_web_is_pointed_at_it()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var ports = DevPorts.Assign([host, site], DevPorts.Flags(["Host=5444", "Host=https:5446"], [host, site]), Pinned, new Dictionary<string, int>(), _ => true, _ => null);

        var issued = DevIssuers.Of(ports, [], _ => null, _ => Issuer("https://localhost:5443/auth/"));
        var commands = Dev.Commands([host, site], ports, _dir, _ => null, issued: issued);

        Assert.Equal("https://localhost:5446/auth/", issued.Set[host.Project]);
        Assert.Equal("https://localhost:5446/auth/", commands[0].Start.Environment[DevIssuers.IssuerVariable]);
        Assert.Equal("https://localhost:5446/auth/", commands[1].Start.Environment[Dev.AuthorityVariable]);
        Assert.Equal("http://localhost:5444", commands[1].Start.Environment[Dev.PlatformVariable]);
        Assert.Contains("its issuer this run is https://localhost:5446/auth/ (Identity__Issuer)", Assert.Single(issued.Said), StringComparison.Ordinal);
    }

    [Fact]
    public void An_issuer_on_a_port_dev_serves_is_kept_and_named_as_every_webs_authority_and_one_off_this_machine_is_left_alone()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var ports = DevPorts.Assign([host, site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Pinned, new Dictionary<string, int>(), _ => true, _ => null);

        var kept = DevIssuers.Of(ports, [], _ => null, _ => Issuer("https://localhost:5443/"));
        var elsewhere = DevIssuers.Of(ports, [], _ => null, _ => Issuer("https://id.acme.example/"));
        var unset = DevIssuers.Of(ports, [], _ => null, _ => null);

        Assert.Equal(("https://localhost:5443/", false), (kept.Issuers[host.Project], kept.Set.ContainsKey(host.Project)));
        Assert.Equal("https://localhost:5443/", Dev.Commands([host, site], ports, _dir, _ => null, issued: kept)[1].Start.Environment[Dev.AuthorityVariable]);
        Assert.Empty(elsewhere.Issuers);
        Assert.Equal("http://localhost:5442", Dev.Commands([host, site], ports, _dir, _ => null, issued: unset)[1].Start.Environment[Dev.AuthorityVariable]);
    }

    [Fact]
    public void An_https_issuer_dev_serves_no_https_for_is_said_with_its_fix_and_set_to_nothing()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var ports = DevPorts.Assign([host], DevPorts.Flags(["Host=5444"], [host]), Pinned, new Dictionary<string, int>(), _ => true, _ => null);

        var issued = DevIssuers.Of(ports, [], _ => null, _ => Issuer("https://localhost:5443/"));

        Assert.Empty(issued.Set);
        Assert.Contains("Fix: give it one, dotnet levee dev --port Host=https:NNNN.", Assert.Single(issued.Said), StringComparison.Ordinal);
    }

    [Fact]
    public void A_public_url_is_the_Hosts_issuer_every_webs_authority_and_handed_with_its_collector_alone()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var ports = DevPorts.Assign([host, site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Pinned, new Dictionary<string, int>(), _ => true, _ => null);

        var issued = DevIssuers.Of(ports, ["https://ada-dev.trycloudflare.com/"], _ => null, _ => Issuer("https://localhost:5443/"));
        var commands = Dev.Commands([host, site], ports, _dir, _ => null, collector: Collector, issued: issued);
        var unhanded = Dev.Commands([host, site], ports, _dir, _ => null, issued: issued);

        Assert.Equal("https://ada-dev.trycloudflare.com/", commands[0].Start.Environment[DevIssuers.IssuerVariable]);
        Assert.Equal("https://ada-dev.trycloudflare.com/", commands[0].Start.Environment[DevShapes.PublicUrlVariable]);
        Assert.Equal("https://ada-dev.trycloudflare.com/", commands[1].Start.Environment[Dev.AuthorityVariable]);
        Assert.False(commands[1].Start.Environment.ContainsKey(DevShapes.PublicUrlVariable));
        Assert.False(unhanded[0].Start.Environment.ContainsKey(DevShapes.PublicUrlVariable));
        Assert.Contains("dotnet levee dev signin --challenge <code>", Assert.Single(issued.Said), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://ada-dev.trycloudflare.com/", "isn't a public https URL")]
    [InlineData("https://ada:secret@ada-dev.trycloudflare.com/", "isn't a public https URL")]
    [InlineData("https://ada-dev.trycloudflare.com/?x=1", "isn't a public https URL")]
    [InlineData("https://localhost:5443/", "isn't a public https URL")]
    [InlineData("Site=https://ada-dev.trycloudflare.com/", "names Site, which isn't a Host dev runs that listens and signs people in")]
    [InlineData("ada-dev.trycloudflare.com", "isn't a public https URL")]
    public void A_public_url_that_isnt_a_public_https_one_for_a_Host_that_signs_in_refuses_the_run(string value, string said)
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var ports = DevPorts.Assign([host, site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Pinned, new Dictionary<string, int>(), _ => true, _ => null);

        Assert.Contains(said, Assert.Throws<CliException>(() => DevIssuers.Of(ports, [value], _ => null, _ => null)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bare_public_url_beside_two_Hosts_that_sign_in_names_neither_and_one_run_outside_development_is_refused()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false, SignsIn: true);
        var admin = new Dev.Runnable("Admin", Project("Admin", """
            { "profiles": { "Admin": { "commandName": "Project", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Staging" } } } }
            """), Web: false, SignsIn: true);
        var ports = DevPorts.Assign([host, admin], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null);

        var both = Assert.Throws<CliException>(() => DevIssuers.Of(ports, ["https://ada-dev.trycloudflare.com/"], _ => null, _ => null));
        var staging = Assert.Throws<CliException>(() => DevIssuers.Of(ports, ["Admin=https://ada-dev.trycloudflare.com/"], _ => null, _ => null));
        var named = DevIssuers.Of(ports, ["host=https://ada-dev.trycloudflare.com/"], _ => null, _ => null);

        Assert.Contains("Fix: name one, --public-url Host=https://ada-dev.trycloudflare.com/.", both.Message, StringComparison.Ordinal);
        Assert.Contains("which dev runs outside Development", staging.Message, StringComparison.Ordinal);
        Assert.Equal("https://ada-dev.trycloudflare.com/", named.Public[host.Project]);
    }

    [Fact]
    public void A_public_url_the_shell_holds_is_handed_to_no_process_dev_starts_for_itself()
    {
        var start = new System.Diagnostics.ProcessStartInfo("open");
        start.Environment[DevShapes.PublicUrlVariable] = "https://ada-dev.trycloudflare.com/";

        Assert.False(Child.Unhanded(start).Environment.ContainsKey(DevShapes.PublicUrlVariable));
    }

    [Fact]
    public void A_launch_profile_that_sets_the_public_url_refuses_the_run()
    {
        var host = new Dev.Runnable("Host", Project("Host", """
            { "profiles": { "Host": { "commandName": "Project", "environmentVariables": { "LEVEE_DEV_PUBLIC_URL": "https://ada-dev.trycloudflare.com/" } } } }
            """), Web: false, SignsIn: true);

        Assert.StartsWith("Host's launchSettings.json sets LEVEE_DEV_PUBLIC_URL, which dotnet levee dev alone sets",
            Assert.Throws<CliException>(() => Dev.NoProfileHandoff([host])).Message, StringComparison.Ordinal);
    }
}
