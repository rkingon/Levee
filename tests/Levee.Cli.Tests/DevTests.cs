using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary><c>dotnet levee dev</c>'s choices, and its runner over processes that are cheap to start.</summary>
public sealed class DevTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly Dev.Runnable Host = new("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);
    private static readonly Dev.Runnable Site = new("Site", "/app/src/Acme.Site/Acme.Site.csproj", Web: true);

    [Fact]
    public async Task It_finds_the_apps_hosts_and_webs_but_not_the_shared_web_library()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));

        var found = Dev.Find(Path.Combine(_dir, "Acme.Billing"));

        Assert.Equal(new[] { ("Host", false, true), ("Site", true, true) }, found.Select(r => (r.Name, r.Web, r.Listens)));
    }

    [Fact]
    public void A_Host_listens_on_the_web_sdk_unless_it_says_it_doesnt_and_stays_a_Host()
    {
        File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), """
            <Solution>
              <Project Path="src/Acme.Server/Acme.Server.csproj" />
              <Project Path="src/Acme.Worker/Acme.Worker.csproj" />
              <Project Path="src/Acme.Relay/Acme.Relay.csproj" />
            </Solution>
            """);
        void Project(string name, string sdk, string properties = "")
        {
            Directory.CreateDirectory(Path.Combine(_dir, "src", name));
            File.WriteAllText(Path.Combine(_dir, "src", name, $"{name}.csproj"),
                $"<Project Sdk=\"{sdk}\"><PropertyGroup><LeveeRole>Host</LeveeRole>{properties}</PropertyGroup></Project>");
        }
        Project("Acme.Server", "Microsoft.NET.Sdk.Web");
        Project("Acme.Worker", "Microsoft.NET.Sdk.Worker");
        Project("Acme.Relay", "Microsoft.NET.Sdk.Web", "<LeveeDevListens>False</LeveeDevListens>");

        var found = Dev.Find(_dir);

        Assert.Equal(new[] { ("Relay", false, false), ("Server", false, true), ("Worker", false, false) }, found.Select(r => (r.Name, r.Web, r.Listens)));
    }

    [Fact]
    public async Task A_Host_or_web_the_solution_doesnt_list_is_never_run()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));
        var app = Path.Combine(_dir, "Acme.Billing");
        // The docs' examples copied into the repository, and a tools/ Host of its own: neither is the app's.
        foreach (var (dir, sdk) in new[] { ("levee-docs/Examples/Examples.Host", "Microsoft.NET.Sdk.Web"), ("tools/Admin", "Microsoft.NET.Sdk.Web") })
        {
            Directory.CreateDirectory(Path.Combine(app, dir));
            File.WriteAllText(Path.Combine(app, dir, $"{Path.GetFileName(dir)}.csproj"), $"<Project Sdk=\"{sdk}\"><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup></Project>");
        }

        var found = Dev.Find(app);

        Assert.Equal(["Host", "Site"], found.Select(r => r.Name));
        Assert.Equal(Path.Combine(app, "src", "Acme.Billing.Host", "Acme.Billing.Host.csproj"), Files.OneProjectOf(app, "Host"));
    }

    [Fact]
    public void Names_choose_by_the_short_or_the_whole_name_and_none_chooses_all()
    {
        Assert.Equal(new[] { Host, Site }, Dev.Choose([Host, Site], []));
        Assert.Equal(new[] { Site }, Dev.Choose([Host, Site], ["site"]));
        Assert.Equal(new[] { Site, Host }, Dev.Choose([Host, Site], ["Acme.Site", "Host", "Site"]));
    }

    [Fact]
    public void A_name_thats_none_of_them_or_an_app_with_nothing_to_run_is_refused_with_its_fix()
    {
        var unknown = Assert.Throws<CliException>(() => Dev.Choose([Host, Site], ["Admin"]));
        var nothing = Assert.Throws<CliException>(() => Dev.Choose([], []));

        Assert.Equal("Admin isn't one of the app's Hosts or webs (Host, Site). Fix: name one of them, or none to run them all.", unknown.Message);
        Assert.Contains("The app has no Host or web to run", nothing.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", nothing.Message, StringComparison.Ordinal);
    }

    private static readonly Dev.Runnable Admin = new("Admin", "/app/src/Acme.Admin/Acme.Admin.csproj", Web: true);

    private static IReadOnlyList<DevPorts.Assigned> Assign(IReadOnlyList<Dev.Runnable> chosen, IReadOnlyDictionary<string, int>? flags = null,
        IReadOnlyDictionary<string, int>? settings = null, IReadOnlyDictionary<string, int>? remembered = null, params int[] taken) =>
        DevPorts.Assign(chosen, (flags ?? new Dictionary<string, int>()).ToDictionary(f => f.Key, f => (IReadOnlyList<DevPorts.Launched>)[new DevPorts.Launched("http", f.Value)]), project => settings?.GetValueOrDefault(project) is { } port and > 0 ? [new DevPorts.Launched("http", port)] : null,
            remembered ?? new Dictionary<string, int>(), port => !taken.Contains(port), port => port == 5000 ? "ControlCenter (pid 619)" : null);

    [Fact]
    public void A_port_is_the_flags_then_its_settings_then_the_one_it_had_then_a_free_one()
    {
        var ports = Assign([Host, Site, Admin],
            flags: new Dictionary<string, int> { [Host.Project] = 5300 },
            settings: new Dictionary<string, int> { [Host.Project] = 5400, [Site.Project] = 5401 },
            remembered: new Dictionary<string, int> { ["Acme.Site"] = 5500, ["Acme.Admin"] = 5501 });

        Assert.Equal([(5300, DevPorts.Source.Flag), (5401, DevPorts.Source.Settings), (5501, DevPorts.Source.Remembered)], ports.Select(p => (p.Port, p.Source)));
        Assert.All(ports, p => Assert.Null(p.Moved));
    }

    [Fact]
    public void A_new_port_is_free_from_5100_up_and_keeps_clear_of_what_others_remember()
    {
        var ports = Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Admin"] = 5100 }, taken: [5101]);

        Assert.Equal([5102, 5103], ports.Select(p => p.Port));
        Assert.All(ports, p => Assert.Equal(DevPorts.Source.Chosen, p.Source));
    }

    [Fact]
    public void A_remembered_port_thats_taken_moves_and_says_so()
    {
        var ports = Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200, ["Acme.Site"] = 5201 }, taken: [5201]);

        Assert.Equal((5200, DevPorts.Source.Remembered, (int?)null), (ports[0].Port, ports[0].Source, ports[0].Moved));
        Assert.Equal((5100, DevPorts.Source.Chosen, (int?)5201), (ports[1].Port, ports[1].Source, ports[1].Moved));
        Assert.Contains("Site  http://localhost:5100  (moved: 5201, its port last time, was taken)", Dev.Listening([Host, Site], ports), StringComparison.Ordinal);
    }

    [Fact]
    public void A_port_chosen_on_purpose_thats_taken_refuses_the_run_naming_what_holds_it()
    {
        var flagged = Assert.Throws<CliException>(() => Assign([Host, Site], flags: new Dictionary<string, int> { [Site.Project] = 5000 }, taken: [5000]));
        var set = Assert.Throws<CliException>(() => Assign([Host, Site], settings: new Dictionary<string, int> { [Host.Project] = 5200, [Site.Project] = 5200 }));

        Assert.StartsWith("Site is to listen on port 5000 (--port Site=5000), which is taken by ControlCenter (pid 619). Fix: ", flagged.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev --port Site=NNNN", flagged.Message, StringComparison.Ordinal);
        Assert.StartsWith("Site is to listen on port 5200 (its launchSettings.json's applicationUrl), which is taken by Host, which dev runs too.", set.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_flag_names_a_project_by_either_name_and_refuses_what_isnt_one()
    {
        var flags = DevPorts.Flags(["Site=5101", "acme.host=5200"], [Host, Site]);
        Assert.Equal((5101, 5200, 2), (flags[Site.Project][0].Port, flags[Host.Project][0].Port, flags.Count));
        Assert.Contains("Fix: --port Site=5101", Assert.Throws<CliException>(() => DevPorts.Flags(["Site:5101"], [Host, Site])).Message, StringComparison.Ordinal);
        Assert.Contains("isn't one of the app's Hosts or webs (Host, Site)", Assert.Throws<CliException>(() => DevPorts.Flags(["Admin=5101"], [Host, Site])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_port_is_remembered_by_its_project_beside_the_others_in_a_file_that_ignores_itself()
    {
        DevPorts.Remember(_dir, Assign([Host], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 }));
        DevPorts.Remember(_dir, Assign([Site], remembered: DevPorts.Remembered(_dir)));

        Assert.Equal(new Dictionary<string, int> { ["Acme.Host"] = 5200, ["Acme.Site"] = 5100 }, DevPorts.Remembered(_dir));
        Assert.Equal(5100, Assign([Site], remembered: DevPorts.Remembered(_dir)).Single().Port);
        Assert.Contains("*", File.ReadAllText(Path.Combine(_dir, ".levee", ".gitignore")), StringComparison.Ordinal);
    }

    [Fact]
    public void Each_process_listens_where_its_given_and_each_web_is_given_the_Hosts_url()
    {
        var ports = Assign([Host, Site, Admin], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 });

        var commands = Dev.Commands([Host, Site, Admin], ports, "/app", _ => null);

        Assert.Equal(["watch", "--project", Host.Project, "--non-interactive", "--", "--urls", "http://localhost:5200"], commands[0].Start.ArgumentList);
        Assert.False(commands[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.Equal("http://localhost:5200", commands[1].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("http://localhost:5200", commands[2].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("Development", commands[2].Start.Environment["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("--urls http://localhost:5100", string.Join(' ', commands[1].Start.ArgumentList.TakeLast(2)));
    }

    [Fact]
    public void A_web_signs_in_against_the_Host_dev_serves_where_the_Host_runs_Levee_Identity()
    {
        var identity = new Dev.Runnable("Host", Path.Combine(_dir, "Acme.Host", "Acme.Host.csproj"), Web: false, SignsIn: true);
        var ports = Assign([identity, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 });

        var signsIn = Dev.Commands([identity, Site], ports, "/app", _ => null);
        var standIn = Dev.Commands([Host, Site], Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 }), "/app", _ => null);

        // localhost, as the Host's issuer is: the web's sign-in refuses a token another host name issued.
        Assert.Equal("http://localhost:5200", signsIn[1].Start.Environment[Dev.AuthorityVariable]);
        Assert.False(signsIn[0].Start.Environment.ContainsKey(Dev.AuthorityVariable));
        Assert.False(standIn[1].Start.Environment.ContainsKey(Dev.AuthorityVariable));
    }

    /// <summary>
    /// A Host drains product events where it composes Levee's events module, as MSBuild evaluates the references of it and of
    /// what it references (the project declaring the app's context references the module): imported or not, never one a
    /// condition leaves out, nor one a project beside the Host's graph (a test) makes.
    /// </summary>
    [Fact]
    public async Task A_Host_drains_as_the_evaluated_references_of_its_graph_say()
    {
        string Project(string name, string body)
        {
            var project = Path.Combine(_dir, "drains", name, $"{name}.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            File.WriteAllText(project, $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>{body}</Project>""");
            return project;
        }
        Project("Adapters", """<ItemGroup><PackageReference Include="Levee.Events" /></ItemGroup>""");
        Project("Off", """<ItemGroup Condition="false"><PackageReference Include="Levee.Events" /></ItemGroup>""");
        Project("Imported", "");
        File.WriteAllText(Path.Combine(_dir, "drains", "Imported", "Directory.Build.props"),
            """<Project><ItemGroup><PackageReference Include="Levee.Events" /></ItemGroup></Project>""");
        Project("Tests", """<ItemGroup><PackageReference Include="Levee.Events" /><ProjectReference Include="../Plain/Plain.csproj" /></ItemGroup>""");
        Dev.Runnable Host(string name, string reference) =>
            new(name, Project(name, $"""<ItemGroup><ProjectReference Include="../{reference}/{reference}.csproj" /></ItemGroup>"""), Web: false);

        var evaluated = await DevDatabase.SigningAsync([Host("Through", "Adapters"), Host("Conditional", "Off"), Host("ByImport", "Imported"), Host("Plain", "Missing")],
            TestContext.Current.CancellationToken);

        Assert.Equal([true, false, true, false], evaluated.Select(r => r.Drains));
    }

    /// <summary>
    /// A Host signs people in as MSBuild evaluates its references to sign-in's Host side, a package's or a project's: not where its
    /// text names it otherwise, in a comment or a property, nor where it references the module alone, as a worker composing the
    /// app does, and so its web is given no authority it doesn't serve.
    /// </summary>
    [Fact]
    public async Task A_Host_signs_people_in_as_its_evaluated_references_say_never_its_text()
    {
        Dev.Runnable Written(string name, string items)
        {
            var project = Path.Combine(_dir, name, $"{name}.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            File.WriteAllText(project, $"""<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>{items}</Project>""");
            return new Dev.Runnable(name, project, Web: false);
        }
        var package = Written("Package", """<ItemGroup><PackageReference Include="levee.identity.host" /></ItemGroup>""");
        var project = Written("Project", """<ItemGroup><ProjectReference Include="../identity/Levee.Identity.Host.csproj" /></ItemGroup>""");
        var removed = Written("Removed", """<!-- Levee.Identity.Host was removed. --><PropertyGroup><Signs>Levee.Identity.Host</Signs></PropertyGroup><ItemGroup><PackageReference Include="Levee.AspNetCore" /></ItemGroup>""");
        var worker = Written("Worker", """<ItemGroup><PackageReference Include="Levee.Identity" /></ItemGroup>""");

        var evaluated = await DevDatabase.SigningAsync([package, project, removed, worker, Site], TestContext.Current.CancellationToken);

        Assert.Equal([true, true, false, false, false], evaluated.Select(r => r.SignsIn));
        var commands = Dev.Commands([evaluated[2], Site], Assign([evaluated[2], Site], remembered: new Dictionary<string, int> { ["Removed"] = 5200 }), "/app", _ => null);
        Assert.False(commands[1].Start.Environment.ContainsKey(Dev.AuthorityVariable));
    }

    [Fact]
    public void With_no_Host_or_several_no_web_is_given_one()
    {
        var other = new Dev.Runnable("Jobs", "/app/src/Acme.Jobs/Acme.Jobs.csproj", Web: false);

        Assert.False(Dev.Commands([Site], Assign([Site]), "/app", _ => null)[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.False(Dev.Commands([Host, other, Site], Assign([Host, other, Site]), "/app", _ => null)[2].Start.Environment.ContainsKey(Dev.PlatformVariable));
    }

    [Fact]
    public void A_web_beside_several_listening_Hosts_is_told_why_it_has_no_platform_unless_its_settings_set_one()
    {
        var other = new Dev.Runnable("Admin", "/app/src/Acme.Admin/Acme.Admin.csproj", Web: false);
        var ports = Assign([Host, other, Site]);

        var said = Assert.Single(Dev.NoPlatform([Host, other, Site], ports, _ => false));

        Assert.StartsWith($"Site is given no Levee:Platform: dev runs 2 Hosts that listen (Host at {ports[0].Url}, Admin at {ports[1].Url}), and which one's catalog "
            + "a web calls isn't dev's to choose; a web generate web wrote refuses to start without it. Fix: set Levee:Platform in Site's settings", said, StringComparison.Ordinal);
        Assert.EndsWith("or run the web with that Host alone: dotnet levee dev Site Host.", said, StringComparison.Ordinal);
        Assert.Empty(Dev.NoPlatform([Host, other, Site], ports, r => r == Site));
        Assert.Empty(Dev.NoPlatform([Host, Site], Assign([Host, Site]), _ => false));
        Assert.Empty(Dev.NoPlatform([Host, Worker, Site], Assign([Host, Worker, Site]), _ => false));
    }

    [Fact]
    public void A_webs_own_platform_is_read_in_the_environment_it_runs_in()
    {
        var project = Path.Combine(_dir, "Acme.Site", "Acme.Site.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, "Acme.Site", "Properties"));
        var web = new Dev.Runnable("Site", project, Web: true);
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "appsettings.Development.json"), """{ "Levee": { "Platform": "http://localhost:5100" } }""");

        Assert.True(Dev.PlatformSet(web, _ => null));
        Assert.False(Dev.PlatformSet(web, n => n == "ASPNETCORE_ENVIRONMENT" ? "Staging" : null));

        // Its launch profile's environment over the one inherited, as dotnet watch hands it.
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Site": { "commandName": "Project", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Staging" } } } }""");
        Assert.False(Dev.PlatformSet(web, n => n == "ASPNETCORE_ENVIRONMENT" ? "Development" : null));
        Assert.True(Dev.PlatformSet(web, n => n == "Levee__Platform" ? "http://localhost:5100" : null));
    }

    private static readonly Dev.Runnable Worker = new("Worker", "/app/src/Acme.Worker/Acme.Worker.csproj", Web: false, Listens: false);

    [Fact]
    public void A_Host_that_doesnt_listen_gets_no_port_no_urls_and_nothing_remembered()
    {
        // A port remembered from before the Worker stopped listening is given up, not held for nothing.
        DevPorts.Remember(_dir, "Acme.Worker", 5300);
        var ports = Assign([Host, Worker, Site]);
        DevPorts.Remember(_dir, ports, [Host, Worker, Site]);

        var commands = Dev.Commands([Host, Worker, Site], ports, "/app", _ => null);

        Assert.Equal([Host, Site], ports.Select(p => p.Runnable));
        Assert.Equal(["watch", "--project", Worker.Project, "--non-interactive"], commands[1].Start.ArgumentList);
        Assert.DoesNotContain("Acme.Worker", DevPorts.Remembered(_dir).Keys);
        var flagged = Assert.Throws<CliException>(() => DevPorts.Flags(["Worker=5300"], [Host, Worker]));
        Assert.StartsWith("--port Worker=5300 names Worker, a Host that doesn't listen", flagged.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: drop --port Worker=5300.", flagged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_Host_listening_or_not_is_given_every_webs_url_by_its_name_and_no_web_is()
    {
        var ports = Assign([Host, Worker, Site, Admin], remembered: new Dictionary<string, int> { ["Acme.Site"] = 5300, ["Acme.Admin"] = 5301 });
        var webs = Dev.Urls([Host, Worker, Site, Admin], ports, new Dictionary<string, int>(), new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null);

        var commands = Dev.Commands([Host, Worker, Site, Admin], ports, "/app", _ => null, urls: webs);

        foreach (var host in commands.Take(2))
        {
            Assert.Equal(("http://localhost:5300", "http://localhost:5301"), (host.Start.Environment["Levee__Webs__Site"], host.Start.Environment["Levee__Webs__Admin"]));
        }
        // What a web inherits is its own; dev sets it none.
        Assert.DoesNotContain(commands.Skip(2).SelectMany(w => w.Start.Environment), v => v.Key.StartsWith("Levee__Webs__", StringComparison.Ordinal)
            && v.Value != Environment.GetEnvironmentVariable(v.Key));
        Assert.Equal($"{Dev.WebsSection}:Site", Dev.WebVariable("Site").Replace("__", ":", StringComparison.Ordinal));
    }

    [Fact]
    public void A_web_dev_runs_has_the_port_it_was_given_this_run_over_the_one_it_had_last_time()
    {
        var ports = Assign([Host, Site], remembered: new Dictionary<string, int> { ["Acme.Site"] = 5300 }, taken: [5300]);

        var webs = Dev.Urls([Host, Site], ports, new Dictionary<string, int> { ["Acme.Site"] = 5300 }, Urls(("Acme.Site", "http", 5300)), _ => null);

        Assert.Equal(ports.Single(p => p.Runnable == Site).Url, webs["Levee__Webs__Site"]);
        Assert.NotEqual("http://localhost:5300", webs["Levee__Webs__Site"]);
    }

    [Fact]
    public void A_web_dev_doesnt_run_has_the_port_it_last_ran_on_else_its_settings_and_one_never_run_has_none()
    {
        var docs = new Dev.Runnable("Docs", "/app/src/Acme.Docs/Acme.Docs.csproj", Web: true);

        // Site last ran on 5300 (its --port then), over the 5101 its launchSettings.json names: a dev running it still listens there.
        // Admin's profile pins https alone (a port 0 for http): it's reached at its https.
        var webs = Dev.Urls([Host, Site, Admin, docs], Assign([Host]), new Dictionary<string, int> { ["Acme.Site"] = 5300 }, Urls(("Acme.Site", "http", 5300)),
            project => project == Site.Project ? [new DevPorts.Launched("http", 5101)]
                : project == Admin.Project ? [new DevPorts.Launched("http", 0), new DevPorts.Launched("https", 7400)] : null);

        Assert.Equal(new Dictionary<string, string>
        {
            ["Levee__Hosts__Host"] = "http://localhost:5100", ["Levee__Webs__Site"] = "http://localhost:5300", ["Levee__Webs__Admin"] = "https://localhost:7400",
        }, webs);
    }

    private static Dictionary<string, IReadOnlyList<DevPorts.Launched>> Urls(params (string Project, string Scheme, int Port)[] given) =>
        given.ToDictionary(g => g.Project, g => (IReadOnlyList<DevPorts.Launched>)[new DevPorts.Launched(g.Scheme, g.Port)]);

    [Fact]
    public void A_web_given_http_over_its_https_pin_is_given_as_http_by_hand_too()
    {
        IReadOnlyList<DevPorts.Launched>? Https(string project) => project == Site.Project ? [new DevPorts.Launched("https", 7101)] : null;
        // dev Host Site --port Site=7101: the flag's http over the profile's https.
        var ports = DevPorts.Assign([Host, Site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>> { [Site.Project] = [new DevPorts.Launched("http", 7101)] }, Https, new Dictionary<string, int>(), _ => true, _ => null);
        DevPorts.Remember(_dir, ports);

        var run = Dev.Urls([Host, Site], ports, DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Https);
        var byHand = Dev.Urls([Host, Site], [], DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Https);

        Assert.Equal("http://localhost:7101", run["Levee__Webs__Site"]);
        Assert.Equal(run, byHand);
    }

    [Fact]
    public void A_port_a_Host_listens_on_beside_its_own_is_no_unrun_webs_by_hand_either()
    {
        IReadOnlyList<DevPorts.Launched>? Pinned(string project) => project == Host.Project ? [new DevPorts.Launched("http", 5180), new DevPorts.Launched("https", 5443)]
            : project == Site.Project ? [new DevPorts.Launched("https", 5443)] : null;
        var ports = DevPorts.Assign([Host], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Pinned, new Dictionary<string, int>(), _ => true, _ => null);
        DevPorts.Remember(_dir, ports);

        var hostOnly = new Dictionary<string, string> { ["Levee__Hosts__Host"] = "http://localhost:5180" };
        Assert.Equal(hostOnly, Dev.Urls([Host, Site], ports, DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Pinned));
        Assert.Equal(hostOnly, Dev.Urls([Host, Site], [], DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Pinned));
        Assert.Equal(["http://localhost:5180", "https://localhost:5443"], DevPorts.RememberedUrls(_dir)["Acme.Host"].Select(l => l.Url));
    }

    [Fact]
    public void A_web_whose_launch_profile_is_https_is_given_as_https_run_or_not()
    {
        IReadOnlyList<DevPorts.Launched>? Https(string project) => project == Site.Project ? [new DevPorts.Launched("https", 7101)] : null;
        var ports = DevPorts.Assign([Host, Site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Https, new Dictionary<string, int>(), _ => true, _ => null);
        DevPorts.Remember(_dir, ports);

        var run = Dev.Urls([Host, Site], ports, DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Https);
        var byHand = Dev.Urls([Host, Site], [], DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Https);

        Assert.Equal("https://localhost:7101", run["Levee__Webs__Site"]);
        Assert.Equal(run, byHand);
    }

    [Fact]
    public void A_web_dev_doesnt_run_is_given_no_url_dev_gave_anything_else()
    {
        // A fresh checkout: Site's launchSettings.json pins 5100, and the Host, run alone, took it.
        var ports = Assign([Host]);
        DevPorts.Remember(_dir, ports);
        DevPorts.Remember(_dir, "levee-acme-dev", 5433);
        IReadOnlyList<DevPorts.Launched>? Pinned(string project) =>
            project == Site.Project ? [new DevPorts.Launched("http", 5100)] : project == Admin.Project ? [new DevPorts.Launched("http", 5433)] : null;

        var run = Dev.Urls([Host, Site, Admin], ports, DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Pinned);
        // dev tool, while that Host runs: nothing assigned, only what's remembered.
        var byHand = Dev.Urls([Host, Site, Admin], [], DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), Pinned);

        Assert.Equal(5100, ports.Single().Port);
        Assert.Equal(new Dictionary<string, string> { ["Levee__Hosts__Host"] = "http://localhost:5100" }, run);
        Assert.Equal(run, byHand);
    }

    [Fact]
    public void A_port_given_to_one_web_over_anothers_last_is_the_ones_it_was_given()
    {
        // dev Host Admin --port Admin=5200, stopped; then dev Host Site --port Site=5200.
        DevPorts.Remember(_dir, Assign([Host, Admin], flags: new Dictionary<string, int> { [Admin.Project] = 5200 }));
        var ports = Assign([Host, Site], flags: new Dictionary<string, int> { [Site.Project] = 5200 }, remembered: DevPorts.Remembered(_dir));
        DevPorts.Remember(_dir, ports);

        var run = Dev.Urls([Host, Site, Admin], ports, DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), _ => null);
        var byHand = Dev.Urls([Host, Site, Admin], [], DevPorts.Remembered(_dir), DevPorts.RememberedUrls(_dir), _ => null);

        Assert.DoesNotContain("Acme.Admin", DevPorts.Remembered(_dir).Keys);
        Assert.Equal(new Dictionary<string, string> { ["Levee__Hosts__Host"] = ports.Single(p => p.Runnable == Host).Url, ["Levee__Webs__Site"] = "http://localhost:5200" }, run);
        Assert.Equal(run, byHand);
    }

    [Fact]
    public void Two_webs_dev_names_alike_are_refused_naming_both()
    {
        var bare = new Dev.Runnable("site", "/app/src/site/site.csproj", Web: true);

        var refused = Assert.Throws<CliException>(() => Dev.OneKeyPerName([Host, Site, bare]));
        // A Worker has no URL to give, so no key to lose.
        Dev.OneKeyPerName([Host, Site, Admin, new Dev.Runnable("site", "/app/src/site/site.csproj", Web: false, Listens: false)]);

        Assert.StartsWith("Acme.Site and site are both Site to dev", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: rename one of the projects.", refused.Message, StringComparison.Ordinal);
        var split = Assert.Throws<CliException>(() => Dev.OneKeyPerName([Host, new Dev.Runnable("Billing__Site", "/app/src/Acme.Billing__Site/Acme.Billing__Site.csproj", Web: true)]));
        Assert.Contains("(Levee:Webs:Billing:Site)", split.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: rename the project without __.", split.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_Hosts_that_listen_named_alike_or_a_Host_and_a_web_are_refused()
    {
        var hosts = Assert.Throws<CliException>(() => Dev.OneKeyPerName([Host, Api, new Dev.Runnable("api", "/app/src/api/api.csproj", Web: false)]));
        // Their keys differ, but dotnet levee dev Api and --port Api= can't tell them apart.
        var mixed = Assert.Throws<CliException>(() => Dev.OneKeyPerName([new Dev.Runnable("Api", "/app/hosts/Api/Api.csproj", Web: false),
            new Dev.Runnable("Api", "/app/webs/Api/Api.csproj", Web: true)]));
        var split = Assert.Throws<CliException>(() => Dev.OneKeyPerName([new Dev.Runnable("Billing__Api", "/app/src/Acme.Billing__Api/Acme.Billing__Api.csproj", Web: false)]));
        Dev.OneKeyPerName([Host, Api, Worker, Site, Admin]);
        Dev.OneKeyPerName([Host, new Dev.Runnable("Billing__Worker", "/app/src/Acme.Billing__Worker/Acme.Billing__Worker.csproj", Web: false, Listens: false)]);

        Assert.Equal("Acme.Api and api are both Api to dev, which gives each Host a Host's URL by that name (Levee:Hosts:Api), so one would be lost. "
            + "Fix: rename one of the projects.", hosts.Message);
        Assert.Equal("Api and Api are both Api to dev, which runs each by that name (dotnet levee dev Api, --port Api=), so one would be taken for the other. "
            + "Fix: rename one of the projects.", mixed.Message);
        Assert.Contains("the variable Levee__Hosts__Billing__Api, and a variable's __ splits it into sections (Levee:Hosts:Billing:Api)", split.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: rename the project without __.", split.Message, StringComparison.Ordinal);
    }

    private static readonly Dev.Runnable Api = new("Api", "/app/src/Acme.Api/Acme.Api.csproj", Web: false);

    [Fact]
    public void Each_Host_listening_or_not_is_given_every_listening_Hosts_url_its_own_included_and_no_web_is()
    {
        var ports = Assign([Host, Api, Worker, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200, ["Acme.Api"] = 5201 });
        var urls = Dev.Urls([Host, Api, Worker, Site], ports, new Dictionary<string, int>(), new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null);

        var commands = Dev.Commands([Host, Api, Worker, Site], ports, "/app", _ => null, urls: urls);

        foreach (var host in commands.Take(3))
        {
            Assert.Equal(("http://localhost:5200", "http://localhost:5201"), (host.Start.Environment["Levee__Hosts__Host"], host.Start.Environment["Levee__Hosts__Api"]));
            Assert.DoesNotContain("Levee__Hosts__Worker", host.Start.Environment.Keys);
        }
        Assert.DoesNotContain(commands[3].Start.Environment, v => v.Key.StartsWith("Levee__Hosts__", StringComparison.Ordinal)
            && v.Value != Environment.GetEnvironmentVariable(v.Key));
        // Two Hosts listen, so a web is given neither as its platform.
        Assert.False(commands[3].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.Equal($"{Dev.HostsSection}:Api", Dev.HostVariable("Api").Replace("__", ":", StringComparison.Ordinal));
    }

    [Fact]
    public void A_lone_Host_is_given_its_own_url_and_a_lone_Worker_none()
    {
        var ports = Assign([Host, Site]);

        var host = Dev.Commands([Host, Site], ports, "/app", _ => null, urls: Dev.Urls([Host, Site], ports, new Dictionary<string, int>(),
            new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null))[0];

        Assert.Equal(ports.Single(p => p.Runnable == Host).Url, host.Start.Environment["Levee__Hosts__Host"]);
        Assert.Empty(Dev.Urls([Worker], [], new Dictionary<string, int>(), Urls(("Acme.Worker", "http", 5300)), _ => null));
    }

    [Fact]
    public void A_Host_dev_doesnt_run_has_the_url_it_last_ran_on_else_its_settings_and_none_another_was_given()
    {
        IReadOnlyList<DevPorts.Launched>? Pinned(string project) => project == Api.Project ? [new DevPorts.Launched("https", 7100)] : null;

        // dev Host, with Api last run on 5300 (a --port), over its profile's 7100; then never run, its profile's.
        var last = Dev.Urls([Host, Api], Assign([Host]), new Dictionary<string, int> { ["Acme.Api"] = 5300 }, Urls(("Acme.Api", "http", 5300)), Pinned);
        var never = Dev.Urls([Host, Api], Assign([Host]), new Dictionary<string, int>(), new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), Pinned);
        // The port it last ran on is the database's now: it's none, not its profile's, since a dev still running it may listen there.
        var taken = Dev.Urls([Host, Api], Assign([Host]), new Dictionary<string, int> { ["levee-acme-dev"] = 5300 }, Urls(("Acme.Api", "http", 5300)), Pinned);

        Assert.Equal("http://localhost:5300", last["Levee__Hosts__Api"]);
        Assert.Equal("https://localhost:7100", never["Levee__Hosts__Api"]);
        Assert.Equal(["Levee__Hosts__Host"], taken.Keys);
    }

    [Fact]
    public void A_web_beside_a_Host_and_a_Worker_is_given_the_Host_that_listens_and_the_list_says_the_Worker_runs()
    {
        var ports = Assign([Host, Worker, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 });

        var commands = Dev.Commands([Host, Worker, Site], ports, "/app", _ => null);

        Assert.Equal("http://localhost:5200", commands[2].Start.Environment[Dev.PlatformVariable]);
        Assert.False(commands[1].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.Equal("Listening (Ctrl+C stops them all):\n  Host    http://localhost:5200\n  Worker  running (no HTTP)\n  Site    http://localhost:5100",
            Dev.Listening([Host, Worker, Site], ports));
    }

    [Fact]
    public void A_port_its_settings_name_is_honored_and_one_its_settings_leave_to_dev_isnt()
    {
        var project = Path.Combine(_dir, "Acme.Site", "Acme.Site.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, "Acme.Site", "Properties"));
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "https://localhost:7101;http://localhost:5101" } } }""");
        Assert.Equal([new DevPorts.Launched("http", 5101), new DevPorts.Launched("https", 7101)], DevPorts.Settings(project));

        // The profile dotnet watch runs, the Project one, whatever comes before it.
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"), """
            { "profiles": {
                "IIS Express": { "commandName": "IISExpress", "applicationUrl": "http://localhost:5999" },
                "Acme.Site": { "commandName": "Project", "applicationUrl": "https://[::1]:5443" } } }
            """);
        Assert.Equal([new DevPorts.Launched("https", 5443)], DevPorts.Settings(project));

        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0" } } }""");
        Assert.Null(DevPorts.Settings(project));

        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0;https://localhost:5443" } } }""");
        Assert.Equal([new DevPorts.Launched("http", 0), new DevPorts.Launched("https", 5443)], DevPorts.Settings(project));
    }

    [Fact]
    public void A_hosts_https_launch_url_is_where_it_listens_and_a_port_dev_chose_is_said()
    {
        var https = DevPorts.Assign([Host, Site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(),
            project => project == Host.Project ? [new DevPorts.Launched("http", 5180), new DevPorts.Launched("https", 5443)] : null,
            new Dictionary<string, int>(), port => port != 5100, _ => null);

        var commands = Dev.Commands([Host, Site], https, "/app", _ => null);

        Assert.Equal(["--urls", "http://localhost:5180;https://localhost:5443"], commands[0].Start.ArgumentList.TakeLast(2));
        Assert.Equal("http://localhost:5180", commands[1].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal(5101, https[1].Port);
        Assert.Equal(["Site: dev chose http://localhost:5101, free now, and keeps it for next time (.levee/dev-ports.json). "
            + "Its launchSettings.json's applicationUrl pins one instead, https as given (https://localhost:<your-port>)."], DevPorts.Chose(https));
        var taken = Assert.Throws<CliException>(() => DevPorts.Assign([Host], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(),
            _ => [new DevPorts.Launched("https", 5443)], new Dictionary<string, int>(), port => port != 5443, _ => null));
        Assert.Contains("Host is to listen on port 5443 (its launchSettings.json's applicationUrl), which is taken", taken.Message, StringComparison.Ordinal);
        var shared = Assert.Throws<CliException>(() => DevPorts.Assign([Host, Site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(),
            project => project == Host.Project ? [new DevPorts.Launched("http", 5180), new DevPorts.Launched("https", 5443)] : [new DevPorts.Launched("http", 5443)],
            new Dictionary<string, int>(), _ => true, _ => null));
        Assert.Contains("Site is to listen on port 5443 (its launchSettings.json's applicationUrl), which is taken by Host, which dev runs too", shared.Message, StringComparison.Ordinal);
        Assert.Equal([5180, 5443, 5101], DevPorts.Reserved(https));

        // A port 0 beside a pinned one leaves the pinned one where it is, and dev picks the other, saying so.
        var mixed = DevPorts.Assign([Host], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => [new DevPorts.Launched("http", 5180), new DevPorts.Launched("https", 0)],
            new Dictionary<string, int>(), port => port != 5100, _ => null);
        Assert.Equal(["http://localhost:5180", "https://localhost:5101"], mixed[0].Urls);
        Assert.Equal([5180, 5101], DevPorts.Reserved(mixed));
        Assert.Equal(["Host: dev chose https://localhost:5101, free now, for its launchSettings.json's port 0; pin it there to keep it."], DevPorts.Chose(mixed));
    }

    [Fact]
    public void Devs_build_says_each_project_as_its_built() =>
        Assert.Equal(["build", "/app/Acme.slnx", "-nologo", "-v:m", .. Child.NoBuildServers], Dev.BuildArguments("/app/Acme.slnx"));

    /// <summary>
    /// An app of a Host, a web, a Tool, a library they share, a migrations project nothing references and a PipelineTest
    /// project whose build fails, as one LEVEE127 fails: in an .slnx of folders, or an .sln as Visual Studio writes it.
    /// </summary>
    private string Unasserted(string kind)
    {
        void Project(string folder, string name, string role, string references = "", string source = "public static class Marker { }")
        {
            Directory.CreateDirectory(Path.Combine(_dir, folder, name));
            File.WriteAllText(Path.Combine(_dir, folder, name, $"{name}.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole></PropertyGroup>
                  <ItemGroup>{references}</ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(_dir, folder, name, "Code.cs"), $"namespace {name.Replace('.', '_')}; {source}");
        }
        var domain = """<ProjectReference Include="../Acme.Domain/Acme.Domain.csproj" />""";
        Project("src", "Acme.Domain", "Domain");
        Project("src", "Acme.Host", "Host", domain);
        Project("src", "Acme.Site", "Web", domain);
        Project("src", "Acme.Tool", "Tool", domain);
        Project("db", "Acme.Migrations", "Infrastructure", """<ProjectReference Include="../../src/Acme.Domain/Acme.Domain.csproj" />""");
        // A role said only in a comment, or under a condition (its role imported, say), is no test's: built.
        Directory.CreateDirectory(Path.Combine(_dir, "src", "Acme.Seed"));
        File.WriteAllText(Path.Combine(_dir, "src", "Acme.Seed", "Code.cs"), "namespace Acme_Seed; public static class Marker { }");
        File.WriteAllText(Path.Combine(_dir, "src", "Acme.Seed", "Acme.Seed.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <!-- <LeveeRole>PipelineTest</LeveeRole> -->
              <Choose><When Condition="'$(Nope)' == 'yes'"><PropertyGroup><LeveeRole>BrowserTest</LeveeRole></PropertyGroup></When></Choose>
              <ItemGroup><ProjectReference Include="../Acme.Domain/Acme.Domain.csproj" /></ItemGroup>
            </Project>
            """);
        Project("tests", "Acme.PipelineTests", "PipelineTest", """<ProjectReference Include="../../src/Acme.Host/Acme.Host.csproj" />""",
            "public static class Unasserted { public const int Outcome = \"no test asserts it\"; }");
        string[] projects = ["src/Acme.Domain/Acme.Domain.csproj", "src/Acme.Host/Acme.Host.csproj", "src/Acme.Site/Acme.Site.csproj", "src/Acme.Tool/Acme.Tool.csproj",
            "src/Acme.Seed/Acme.Seed.csproj", "db/Acme.Migrations/Acme.Migrations.csproj", "tests/Acme.PipelineTests/Acme.PipelineTests.csproj"];
        if (kind == "slnx")
        {
            File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), $"""
                <Solution>
                  <Folder Name="/src/">{string.Concat(projects.Where(p => p.StartsWith("src/", StringComparison.Ordinal)).Select(p => $"<Project Path=\"{p}\" />"))}</Folder>
                  <Project Path="./db/Acme.Migrations/Acme.Migrations.csproj" />
                  <Folder Name="/tests/"><Project Path="tests/Acme.PipelineTests/Acme.PipelineTests.csproj" /></Folder>
                </Solution>
                """);
            return Path.Combine(_dir, "Acme.slnx");
        }
        // As Visual Studio writes one: backslashes, a configuration for each project.
        var ids = projects.Select(_ => Guid.NewGuid().ToString("B").ToUpperInvariant()).ToList();
        File.WriteAllText(Path.Combine(_dir, "Acme.sln"), string.Join("\r\n",
        [
            "Microsoft Visual Studio Solution File, Format Version 12.00",
            .. projects.Zip(ids).SelectMany(p => new[]
            {
                $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{Path.GetFileNameWithoutExtension(p.First)}\", \"{p.First.Replace('/', '\\')}\", \"{p.Second}\"",
                "EndProject",
            }),
            "Global",
            "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution",
            "\t\tDebug|Any CPU = Debug|Any CPU",
            "\tEndGlobalSection",
            "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution",
            .. ids.SelectMany(id => new[] { $"\t\t{id}.Debug|Any CPU.ActiveCfg = Debug|Any CPU", $"\t\t{id}.Debug|Any CPU.Build.0 = Debug|Any CPU" }),
            "\tEndGlobalSection",
            "EndGlobal",
            "",
        ]));
        return Path.Combine(_dir, "Acme.sln");
    }

    [Theory]
    [InlineData("<PropertyGroup><LeveeRole>UnitTest</LeveeRole></PropertyGroup>", false)]
    [InlineData("<PropertyGroup><LeveeRole>PipelineTest</LeveeRole></PropertyGroup>", false)]
    [InlineData("<PropertyGroup><LeveeRole> BrowserTest </LeveeRole></PropertyGroup>", false)]
    [InlineData("<PropertyGroup><LeveeRole>TestSupport</LeveeRole></PropertyGroup>", false)]
    [InlineData("<PropertyGroup><LeveeRole>PipelineTest</LeveeRole></PropertyGroup><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup>", true)]
    [InlineData("<PropertyGroup><LeveeRole Condition=\"'$(X)' == 'y'\">PipelineTest</LeveeRole></PropertyGroup>", true)]
    [InlineData("<PropertyGroup Condition=\"'$(X)' == 'y'\"><LeveeRole>PipelineTest</LeveeRole></PropertyGroup>", true)]
    [InlineData("<Target Name=\"T\"><PropertyGroup><LeveeRole>PipelineTest</LeveeRole></PropertyGroup></Target>", true)]
    [InlineData("<!-- <LeveeRole>PipelineTest</LeveeRole> -->", true)]
    [InlineData("<Import Project=\"role.props\" />", true)]
    [InlineData("<PropertyGroup><LeveeRole>PipelineTest</LeveeRole>", true)]
    public async Task A_project_is_left_out_of_devs_build_only_where_its_own_file_says_unconditioned_that_its_a_tests(string body, bool built)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "P"));
        File.WriteAllText(Path.Combine(_dir, "P", "P.csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\">{body}</Project>");
        File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), """<Solution><Project Path="P/P.csproj" /><Project Path="Gone/Gone.csproj" /></Solution>""");

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(_dir, Path.Combine(_dir, "Acme.slnx"), _ => null, TestContext.Current.CancellationToken)));

        // An entry whose file is gone is kept, as the solution's own build reports it.
        Assert.Equal(built ? ["P/P.csproj", "Gone/Gone.csproj"] : ["Gone/Gone.csproj"],
            json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
    }

    [Theory]
    // A Directory.Build.targets, imported after the project's own file, under what the solution's build gives each project.
    [InlineData("<Project><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup></Project>", "", true)]
    [InlineData("<Project><PropertyGroup Condition=\"'$(BuildingSolutionFile)' == 'true'\"><LeveeRole>Host</LeveeRole></PropertyGroup></Project>", "", true)]
    [InlineData("<Project><PropertyGroup><LeveeRole>UnitTest</LeveeRole></PropertyGroup></Project>", "", false)]
    [InlineData("<Project><PropertyGroup><Unrelated>true</Unrelated></PropertyGroup></Project>", "", false)]
    // One MSBuild can't evaluate leaves its role unknown.
    [InlineData("<Project><PropertyGroup><LeveeRole>Host", "", true)]
    // An import in the project after its role, or a targets file it names in place of a Directory.Build.targets.
    [InlineData(null, "<Import Project=\"role.targets\" />", true)]
    [InlineData(null, "<PropertyGroup><DirectoryBuildTargetsPath>$(MSBuildProjectDirectory)/role.targets</DirectoryBuildTargetsPath></PropertyGroup>", true)]
    public async Task A_tests_role_an_import_after_its_own_file_makes_another_is_built(string? targets, string after, bool built)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "P"));
        File.WriteAllText(Path.Combine(_dir, "P", "P.csproj"),
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>PipelineTest</LeveeRole></PropertyGroup>{after}</Project>");
        File.WriteAllText(Path.Combine(_dir, "P", "role.targets"), "<Project><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        if (targets is not null)
        {
            File.WriteAllText(Path.Combine(_dir, "Directory.Build.targets"), targets);
        }
        File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), """<Solution><Project Path="P/P.csproj" /></Solution>""");

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(_dir, Path.Combine(_dir, "Acme.slnx"), _ => null, TestContext.Current.CancellationToken)));

        Assert.Equal(built ? ["P/P.csproj"] : [], json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
    }

    [Fact]
    public async Task A_solutions_test_projects_are_evaluated_a_bounded_number_at_a_time()
    {
        var tests = Enumerable.Range(1, 6).Select(i => $"T{i}/T{i}.csproj").ToList();
        foreach (var project in tests)
        {
            Directory.CreateDirectory(Path.Combine(_dir, Path.GetDirectoryName(project)!));
            File.WriteAllText(Path.Combine(_dir, project), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><LeveeRole>UnitTest</LeveeRole></PropertyGroup></Project>");
        }
        File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), $"<Solution>{string.Concat(tests.Select(t => $"<Project Path=\"{t}\" />"))}</Solution>");
        var entered = 0;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Evaluate(string project, string solution, Dev.ProjectConfiguration configuration, CancellationToken ct)
        {
            Interlocked.Increment(ref entered);
            await held.Task.WaitAsync(ct);
            return true;
        }

        var filtering = Dev.BuildFilterAsync(_dir, Path.Combine(_dir, "Acme.slnx"), _ => null, Evaluate, 2, TestContext.Current.CancellationToken);

        try
        {
            // Every evaluation is started before the filter's first await: those past the bound wait for a slot.
            Assert.Equal(2, Volatile.Read(ref entered));
        }
        finally
        {
            held.SetResult();
        }
        var filter = await filtering;
        Assert.Equal(tests.Count, entered);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(filter));
        Assert.Empty(json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray());
    }

    [Theory]
    // The solution's build gives the project Release, where an import makes it the Tool: by the solution's own mapping, or by
    // the configuration the environment names. A .sln's lines are split at ";".
    [InlineData("sln", "Debug|Any CPU = Debug|Any CPU", "Debug|Any CPU.ActiveCfg = Release|Any CPU", null, true)]
    [InlineData("sln", "Debug|Any CPU = Debug|Any CPU;Release|Any CPU = Release|Any CPU",
        "Debug|Any CPU.ActiveCfg = Debug|Any CPU;Release|Any CPU.ActiveCfg = Release|Any CPU", "Release", true)]
    [InlineData("sln", "Debug|Any CPU = Debug|Any CPU;Release|Any CPU = Release|Any CPU",
        "Debug|Any CPU.ActiveCfg = Debug|Any CPU;Release|Any CPU.ActiveCfg = Release|Any CPU", null, false)]
    [InlineData("slnx", "", "<BuildType Solution=\"Debug|*\" Project=\"Release\" />", null, true)]
    [InlineData("slnx", "", "", "Release", true)]
    [InlineData("slnx", "", "", null, false)]
    // One whose configuration there can't be read: one the solution doesn't have, a platform a .slnx maps.
    [InlineData("sln", "Debug|Any CPU = Debug|Any CPU", "Debug|Any CPU.ActiveCfg = Debug|Any CPU", "Staging", true)]
    [InlineData("slnx", "<Configurations><Platform Name=\"x64\" /></Configurations>", "", null, true)]
    // The environment's configuration in any spelling, as MSBuild reads it.
    [InlineData("sln", "Debug|Any CPU = Debug|Any CPU;Release|Any CPU = Release|Any CPU",
        "Debug|Any CPU.ActiveCfg = Debug|Any CPU;Release|Any CPU.ActiveCfg = Release|Any CPU", "Release", true, "configuration")]
    [InlineData("slnx", "", "", "Release", true, "CONFIGURATION")]
    public async Task A_tests_role_is_read_under_the_configuration_the_solutions_build_gives_it_and_one_it_cant_read_is_built(
        string kind, string declared, string mapped, string? configuration, bool built, string variable = "Configuration")
    {
        Directory.CreateDirectory(Path.Combine(_dir, "P"));
        File.WriteAllText(Path.Combine(_dir, "P", "P.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>PipelineTest</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(_dir, "Directory.Build.targets"),
            "<Project><PropertyGroup Condition=\"'$(Configuration)' == 'Release'\"><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        var solution = Path.Combine(_dir, $"Acme.{kind}");
        const string id = "{22222222-2222-2222-2222-222222222222}";
        File.WriteAllText(solution, kind == "slnx"
            ? $"<Solution>{declared}<Project Path=\"P/P.csproj\">{mapped}</Project></Solution>"
            : string.Join("\r\n",
            [
                "Microsoft Visual Studio Solution File, Format Version 12.00",
                $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"P\", \"P\\P.csproj\", \"{id}\"",
                "EndProject",
                "Global",
                "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution",
                .. declared.Split(';').Select(l => $"\t\t{l}"),
                "\tEndGlobalSection",
                "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution",
                .. mapped.Split(';').Select(l => $"\t\t{id}.{l}"),
                "\tEndGlobalSection",
                "EndGlobal",
                "",
            ]));

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(_dir, solution,
            name => name == variable ? configuration : null, TestContext.Current.CancellationToken, [variable])));

        Assert.Equal(built ? [kind == "slnx" ? "P/P.csproj" : "P\\P.csproj"] : [],
            json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
    }

    /// <summary>A role an import gives by the solution's whole configuration, which MSBuild writes as it builds the solution: built.</summary>
    [Fact]
    public async Task A_tests_role_given_by_the_solutions_whole_configuration_is_built()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "P"));
        File.WriteAllText(Path.Combine(_dir, "P", "P.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>PipelineTest</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(_dir, "Directory.Build.targets"),
            "<Project><PropertyGroup Condition=\"'$(CurrentSolutionConfigurationContents)' != ''\"><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(_dir, "Acme.slnx"), """<Solution><Project Path="P/P.csproj" /></Solution>""");

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(_dir, Path.Combine(_dir, "Acme.slnx"), _ => null,
            TestContext.Current.CancellationToken, [])));

        Assert.Equal(["P/P.csproj"], json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
    }

    [Fact]
    public async Task A_test_in_a_checkout_whose_path_holds_a_property_separator_is_left_out_all_the_same()
    {
        var root = Path.Combine(_dir, "acme,dev;1");
        Directory.CreateDirectory(Path.Combine(root, "P"));
        File.WriteAllText(Path.Combine(root, "P", "P.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>PipelineTest</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(root, "Acme,Desk.slnx"), """<Solution><Project Path="P/P.csproj" /></Solution>""");

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(root, Path.Combine(root, "Acme,Desk.slnx"), _ => null, TestContext.Current.CancellationToken)));

        Assert.Empty(json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray());
    }

    [Theory]
    [InlineData("slnx")]
    [InlineData("sln")]
    public async Task Devs_build_keeps_every_project_the_solution_builds_whatever_its_kind_and_no_solution_folder(string kind)
    {
        foreach (var (folder, file, body) in new[]
        {
            ("P", "P.csproj", "<PropertyGroup><LeveeRole>Domain</LeveeRole></PropertyGroup>"),
            ("T", "T.csproj", "<PropertyGroup><LeveeRole>UnitTest</LeveeRole></PropertyGroup>"),
            ("build", "Assets.build", "<Target Name=\"Build\" />"),
        })
        {
            Directory.CreateDirectory(Path.Combine(_dir, folder));
            File.WriteAllText(Path.Combine(_dir, folder, file), $"<Project Sdk=\"Microsoft.NET.Sdk\">{body}</Project>");
        }
        var solution = Path.Combine(_dir, $"Acme.{kind}");
        File.WriteAllText(solution, kind == "slnx"
            ? """<Solution><Folder Name="/src/"><Project Path="P/P.csproj" /></Folder><Project Path="T/T.csproj" /><Project Path="build/Assets.build" /></Solution>"""
            : string.Join("\r\n",
            [
                "Microsoft Visual Studio Solution File, Format Version 12.00",
                "Project(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"src\", \"src\", \"{11111111-1111-1111-1111-111111111111}\"",
                "EndProject",
                "Project(\"{9A19103F-16F7-4668-BE54-9A1E7A4F7556}\") = \"P\", \"P\\P.csproj\", \"{22222222-2222-2222-2222-222222222222}\"",
                "EndProject",
                "Project(\"{9A19103F-16F7-4668-BE54-9A1E7A4F7556}\") = \"T\", \"T\\T.csproj\", \"{33333333-3333-3333-3333-333333333333}\"",
                "EndProject",
                "Project(\"{13B669BE-BB05-4DDF-9536-439F39A36129}\") = \"Assets\", \"build\\Assets.build\", \"{44444444-4444-4444-4444-444444444444}\"",
                "EndProject",
                "",
            ]));

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(await Dev.BuildFilterAsync(_dir, solution, _ => null, TestContext.Current.CancellationToken)));

        Assert.Equal(kind == "slnx" ? ["P/P.csproj", "build/Assets.build"] : ["P\\P.csproj", "build\\Assets.build"],
            json.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
    }

    [Theory]
    [InlineData("slnx")]
    [InlineData("sln")]
    public async Task Devs_build_is_its_solution_without_its_tests_each_entry_as_the_solution_spells_it(string kind)
    {
        var solution = Unasserted(kind);

        var filter = await Dev.BuildFilterAsync(_dir, solution, _ => null, TestContext.Current.CancellationToken);

        Assert.Equal(Dev.BuildFilterFile(_dir), filter);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(filter));
        var named = json.RootElement.GetProperty("solution");
        Assert.Equal(solution, Path.GetFullPath(named.GetProperty("path").GetString()!, Path.GetDirectoryName(filter)!));
        var listed = Files.SolutionEntries(solution).Select(e => e.Listed).Where(e => e.EndsWith(".csproj", StringComparison.Ordinal)).ToList();
        Assert.Equal(listed.Where(e => !e.Contains("PipelineTests", StringComparison.Ordinal)), named.GetProperty("projects").EnumerateArray().Select(p => p.GetString()!));
        Assert.Contains("*", File.ReadAllLines(Path.Combine(_dir, ".levee", ".gitignore")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, ".levee"), "*.tmp"));
    }

    [Theory]
    [InlineData("slnx")]
    [InlineData("sln")]
    public async Task A_test_project_that_fails_its_build_keeps_nothing_dev_runs_from_starting_clean_or_again_and_still_fails_the_solutions(string kind)
    {
        var solution = Unasserted(kind);
        var ct = TestContext.Current.CancellationToken;
        async Task<(int Code, string Said)> DevAsync()
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TimeSpan.FromMinutes(3));
            // Past its build, dev reads what the Host declares, and --off a provider none declares stops it there: as far as a start.
            var code = await global::Levee.Cli.Cli.RunAsync(["dev", "--no-database", "--off", "ghost"], output, error, _dir, ct: bounded.Token);
            return (code, $"{output}{error}");
        }

        var clean = await DevAsync();
        string[] built = ["src/Acme.Host", "src/Acme.Site", "src/Acme.Tool", "src/Acme.Seed", "db/Acme.Migrations"];
        var each = built.Select(p => File.Exists(Path.Combine(_dir, p, "bin", "Debug", "net10.0", $"{Path.GetFileName(p)}.dll"))).ToList();
        var tests = Directory.Exists(Path.Combine(_dir, "tests", "Acme.PipelineTests", "bin"));
        var again = await DevAsync();
        // One node: this fixture's parallel solution build can race its own copies, which is no part of what's asserted.
        var whole = await Child.RunAsync(Child.Dotnet([.. Dev.BuildArguments(solution), "-m:1"], _dir), Child.Build, ct);

        Assert.All(new[] { clean, again }, run =>
        {
            Assert.DoesNotContain("The build failed", run.Said, StringComparison.Ordinal);
            Assert.Contains("ghost: no Host this run starts in Development declares it", run.Said, StringComparison.Ordinal);
        });
        Assert.All(each, Assert.True);
        Assert.False(tests);
        Assert.NotEqual(0, whole.Code);
        Assert.Contains("error CS0029", whole.Said + whole.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_port_something_listens_on_everywhere_isnt_free()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        Assert.False(DevPorts.Free(port));
    }

    [Fact]
    public async Task Outside_an_app_it_says_where_to_run_it()
    {
        using var error = new StringWriter();

        Assert.Equal(1, await global::Levee.Cli.Cli.RunAsync(["dev"], TextWriter.Null, error, _dir, ct: TestContext.Current.CancellationToken));
        Assert.Contains("No solution at or above", error.ToString(), StringComparison.Ordinal);
        Assert.Contains(" Fix: ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_webs_of_one_workspace_missing_their_vite_install_once_at_its_root()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--web", "Admin", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));
        var app = Path.Combine(_dir, "Acme.Billing");
        var webs = Dev.Find(app);

        static IEnumerable<(string, string)> Said(IReadOnlyList<(string Directory, IReadOnlyList<string> Command)> installs) =>
            installs.Select(i => (i.Directory, string.Join(' ', i.Command)));

        var both = Dev.Installs(webs, _ => true);
        var throughCorepack = Dev.Installs(webs, file => file == "corepack");
        Installed(Path.Combine(app, "src", "Acme.Billing.Site", "ui"));
        var one = Dev.Installs(webs, _ => true);
        Installed(Path.Combine(app, "src", "Acme.Billing.Admin", "ui"));

        Assert.Equal([(app, "pnpm install")], Said(both));
        Assert.Equal([(app, "corepack pnpm install")], Said(throughCorepack));
        Assert.Equal([(app, "pnpm install")], Said(one));
        Assert.Empty(Dev.Installs(webs, _ => true));
    }

    private static void Installed(string ui)
    {
        Directory.CreateDirectory(Path.Combine(ui, "node_modules", "vite", "bin"));
        File.WriteAllText(Path.Combine(ui, "node_modules", "vite", "bin", "vite.js"), "");
    }

    [Fact]
    public async Task Pnpm_missing_with_no_corepack_to_provide_it_is_refused_with_its_fix()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await global::Levee.Cli.Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], output, output, _dir, ct: TestContext.Current.CancellationToken));
        var webs = Dev.Find(Path.Combine(_dir, "Acme.Billing"));

        var refused = Assert.Throws<CliException>(() => Dev.Installs(webs, _ => false));

        Assert.Contains("neither pnpm nor corepack, which provides it, is on the PATH", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: run corepack enable", refused.Message, StringComparison.Ordinal);
        Assert.Contains("npm install -g pnpm@10", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "node isn't on the PATH")]
    [InlineData("v18.20.0\n", "Node.js v18.20.0 is older than Vite runs on")]
    [InlineData("v22.11.0", "Node.js v22.11.0 is older than Vite runs on")]
    public void Node_missing_or_too_old_is_refused_with_its_fix(string? version, string said)
    {
        var problem = Dev.NodeProblem(version);

        Assert.Contains(said, problem, StringComparison.Ordinal);
        Assert.Contains("Fix: install Node.js 22 LTS", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v20.19.0")]
    [InlineData("v22.12.0")]
    [InlineData("v24.1.0")]
    public void Node_vite_runs_on_is_taken(string version) => Assert.Null(Dev.NodeProblem(version));

    [Fact(Timeout = 60_000)]
    public async Task Each_line_is_prefixed_with_its_process_and_stopping_kills_every_process_with_what_it_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var pids = Path.Combine(_dir, "pids");
        // Outliving the test, so only the kill ends it.
        ProcessStartInfo Started(string name) => new("sh", ["-c", $"sleep 300 & echo $! >> {pids}; echo {name} started; echo 'Now listening on: http://localhost:5200'; wait"]);

        var running = Dev.RunAllAsync([("Host", Started("host"), true), ("Site", Started("site"), true)], output, stop.Token);
        while (Count(output, "started") < 2)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        var said = Said(output);
        Assert.Contains("Host | host started", said, StringComparison.Ordinal);
        Assert.Contains("Site | site started", said, StringComparison.Ordinal);
        foreach (var pid in File.ReadAllLines(pids).Select(int.Parse))
        {
            await Processes.ExitedAsync(pid, TestContext.Current.CancellationToken);
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task A_process_that_ends_on_its_own_is_said_and_the_rest_go_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();

        var listed = 0;

        var running = Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 0.5; exit 3"), true), ("Site", Shell("echo 'Now listening on: http://localhost:5100'; sleep 30"), true)],
            output, stop.Token, () => Interlocked.Increment(ref listed));
        while (Count(output, "Host | exited (3)") < 1 || Count(output, "Site | Now listening") < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.False(running.IsCompleted);
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        Assert.Equal(1, listed);
        Assert.DoesNotContain("before it listened", Said(output), StringComparison.Ordinal);
    }

    private static ProcessStartInfo Shell(string script) => new("sh", ["-c", script]);

    [Theory(Timeout = 60_000)]
    [InlineData("Now listening on: http://localhost:5200")]
    [InlineData("dotnet watch : Waiting for changes")]
    [InlineData("dotnet watch : Fix the error to continue or press Ctrl+C to exit.")]
    public async Task Each_watch_starts_once_the_one_before_it_has_built_so_no_two_build_what_they_share_together(string built)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var done = Path.Combine(_dir, "done");
        var site = $"levee-dev-site-{Guid.NewGuid():N}";

        var running = Dev.RunAllAsync([
            ("Host", Shell($"echo building; while [ ! -e {done} ]; do sleep 0.05; done; echo '{built}'; sleep 300"), true),
            ("Site", Shell($": {site}; echo 'Now listening on: http://localhost:5100'; sleep 300"), true)], output, stop.Token);
        try
        {
            while (Count(output, "Host | building") < 1)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.False(Running(site), "Site started while Host's watch was still building.");
            await File.WriteAllTextAsync(done, "", TestContext.Current.CancellationToken);
            while (Count(output, "Site | Now listening") < 1)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            await stop.CancelAsync();
            Assert.Equal(0, await running);
        }
    }

    private static bool Running(string marker)
    {
        using var pgrep = Process.Start(new ProcessStartInfo("pgrep", ["-f", marker]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        pgrep.WaitForExit();
        return pgrep.ExitCode == 0;
    }

    [Fact(Timeout = 60_000)]
    public async Task A_watch_that_ends_before_it_listened_is_reported_with_its_last_lines_and_stops_the_rest()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var output = new StringWriter();
        var lines = string.Concat(Enumerable.Range(1, Dev.Recent + 5).Select(i => $"echo line {i}; "));

        var code = await Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 30"), true), ("Site", Shell($"{lines}exit 3"), true)],
            output, TestContext.Current.CancellationToken);

        Assert.Equal(3, code);
        var said = Said(output);
        var report = said[said.IndexOf("Site's dotnet watch ended", StringComparison.Ordinal)..];
        Assert.StartsWith("Site's dotnet watch ended (exit 3) before Site listened, so dev stops the rest. Its last lines:\n    line 6\n", report, StringComparison.Ordinal);
        Assert.Contains($"\n    line {Dev.Recent + 5}\n  Fix: correct what they say, then run dotnet levee dev again.", report, StringComparison.Ordinal);
        Assert.DoesNotContain("    line 5\n", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Host | exited", said, StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task An_app_that_exits_or_a_build_that_fails_under_its_watch_is_reported_at_once_and_the_rest_go_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        // As dotnet watch writes them: the app it ran exited with a runtime's HRESULT, and a build failed; each waits for a save.
        // Its frames more than a report repeats, which would push the exception's message out of it.
        var frames = string.Concat(Enumerable.Range(1, Dev.Recent + 5).Select(i => $"echo '   at Program.Frame{i}()'; "));
        var crashed = Shell($"echo 'Unhandled exception. System.BadImageFormatException'; {frames}echo '   --- End of stack trace from previous location ---'; "
            + "echo 'dotnet watch : [Acme.Site (net10.0)] Exited with error code -2147450743'; "
            + "echo 'dotnet watch : Waiting for a file to change before restarting ...'; sleep 30");
        var broken = Shell("echo 'Program.cs(4,22): error CS1525: Invalid expression term'; echo 'Build FAILED.'; "
            + "echo 'dotnet watch : Fix the error to continue or press Ctrl+C to exit.'; sleep 30");

        var running = Dev.RunAllAsync([("Admin", broken, true), ("Site", crashed, true)], output, stop.Token);
        while (Count(output, "Fix: correct what they say and save") < 2)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.False(running.IsCompleted);
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        var said = Said(output);
        Assert.Contains("Site exited (exit -2147450743, 0x80008089) before it listened. Its last lines:\n    Unhandled exception. System.BadImageFormatException\n"
            + "    dotnet watch : [Acme.Site (net10.0)] Exited with error code -2147450743\n"
            + "  Fix: correct what they say and save: dotnet watch builds and starts Site again, and the rest go on running.", said, StringComparison.Ordinal);
        Assert.Contains("Admin's build failed under dotnet watch. Its last lines:\n    Program.cs(4,22): error CS1525: Invalid expression term\n    Build FAILED.\n", said, StringComparison.Ordinal);
    }

    // As a generic host's console lifetime writes it: no URL, ever.
    private const string Started = "info: Microsoft.Hosting.Lifetime[0]\n      Application started. Press Ctrl+C to shut down.";

    [Fact(Timeout = 60_000)]
    public async Task A_Worker_alone_is_up_once_its_host_has_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var listed = 0;

        var running = Dev.RunAllAsync([("Worker", Shell($"printf '{Started}\\n'; sleep 30"), false)], output, stop.Token, () => Interlocked.Increment(ref listed));
        while (Volatile.Read(ref listed) < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        Assert.Equal(1, listed);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Worker_that_exits_before_its_host_started_is_reported_as_failing_before_it_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var listed = 0;
        // Its watch has started it, which isn't its host started: a crash in its startup comes after.
        var crashed = Shell("echo 'dotnet watch : Waiting for changes'; echo 'Unhandled exception. System.InvalidOperationException: Postgres:Host is unset.'; "
            + "echo 'dotnet watch : [Acme.Worker (net10.0)] Exited with error code 134'; sleep 30");

        var running = Dev.RunAllAsync([("Worker", crashed, false)], output, stop.Token, () => Interlocked.Increment(ref listed));
        while (Count(output, "Fix: correct what they say and save") < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        Assert.Equal(0, listed);
        Assert.Contains("Worker exited (exit 134) before it started. Its last lines:", Said(output), StringComparison.Ordinal);
        Assert.Equal(1, await Dev.RunAllAsync([("Worker", Shell("echo building; exit 0"), false)], output, TestContext.Current.CancellationToken));
        Assert.Contains("Worker's dotnet watch ended (exit 0) before Worker started, so dev stops the rest.", Said(output), StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Host_a_Worker_and_a_web_are_listed_once_all_three_are_up_the_Worker_by_its_start()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var started = Path.Combine(_dir, "started");
        var ports = Assign([Host, Worker, Site], remembered: new Dictionary<string, int> { ["Acme.Host"] = 5200 });
        var listed = 0;

        var running = Dev.RunAllAsync([
            ("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 30"), true),
            ("Worker", Shell($"echo 'dotnet watch : Waiting for changes'; while [ ! -e {started} ]; do sleep 0.05; done; printf '{Started}\\n'; sleep 30"), false),
            ("Site", Shell("echo 'Now listening on: http://localhost:5100'; sleep 30"), true)],
            output, stop.Token, () =>
            {
                Interlocked.Increment(ref listed);
                lock (output)
                {
                    output.WriteLine(Dev.Listening([Host, Worker, Site], ports));
                }
            });
        while (Count(output, "Site   | Now listening") < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.Equal(0, Volatile.Read(ref listed));
        await File.WriteAllTextAsync(started, "", TestContext.Current.CancellationToken);
        while (Volatile.Read(ref listed) < 1)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        await stop.CancelAsync();

        Assert.Equal(0, await running);
        Assert.Contains("  Worker  running (no HTTP)", Said(output), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dotnet watch : [Acme.Site (net10.0)] Exited with error code 134", false, 134)]
    [InlineData("dotnet watch ❌ [Acme.Site (net10.0)] Exited with error code -2147450743", false, -2147450743)]
    [InlineData("dotnet watch : [Acme.Site (net10.0)] Exited", false, 0)]
    [InlineData("dotnet watch : Exited with unknown error code", false, null)]
    [InlineData("dotnet watch : Fix the error to continue or press Ctrl+C to exit.", true, null)]
    public void A_watchs_failure_is_read_from_its_line(string line, bool build, int? code) => Assert.Equal(new Dev.Failure(build, code), Dev.Watched(line));

    [Fact]
    public void A_watch_that_started_its_app_is_read_from_its_line()
    {
        Assert.True(Dev.Launched("dotnet watch : Waiting for changes"));
        Assert.True(Dev.Launched("dotnet watch ⌚ Waiting for changes"));
        Assert.False(Dev.Launched("dotnet watch : Waiting for a file to change before restarting ..."));
        Assert.False(Dev.Launched("info: Waiting for changes"));
    }

    [Theory]
    [InlineData("dotnet watch : Unable to apply changes due to compilation errors.")]
    [InlineData("dotnet watch : Waiting for a file to change before restarting ...")]
    [InlineData("info: Exited with error code 3")]
    [InlineData("dotnet watch : Build succeeded: Acme.Site")]
    public void A_line_that_isnt_a_watchs_failure_isnt_read_as_one(string line) => Assert.Null(Dev.Watched(line));

    private static string Said(StringWriter output)
    {
        lock (output)
        {
            return output.ToString();
        }
    }

    private static int Count(StringWriter output, string part) => Said(output).Split(part).Length - 1;
}
