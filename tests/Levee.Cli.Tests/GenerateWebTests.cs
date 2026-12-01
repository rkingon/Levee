using System.Diagnostics;
using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate web</c> and <c>new --web</c> write and refuse, and <c>dotnet levee dev</c>'s choices, without
/// building; ScaffoldWebTests builds what they write and runs its tests.
/// </summary>
public sealed class GenerateWebTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-web-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(int Code, string Output, string Error)> Run(string directory, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, directory, ct: TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }

    private string App => Path.Combine(_dir, "Acme.Billing");

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([App, .. path]));

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    [Fact]
    public async Task New_with_two_webs_writes_each_through_the_generator_and_one_shared_project()
    {
        var (code, output, error) = await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--web", "Admin", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var solution = Read("Acme.Billing.slnx");
        foreach (var project in new[] { "Acme.Billing.Web", "Acme.Billing.Site", "Acme.Billing.Admin" })
        {
            Assert.Equal(1, Count(solution, $"\"src/{project}/{project}.csproj\""));
        }
        Assert.Equal(1, Count(Read("Directory.Packages.props"), "<PackageVersion Include=\"Levee.Web\" "));
        Assert.Equal(1, Count(Read("Directory.Packages.props"), "<PackageVersion Include=\"Levee.Client\" "));
        var tests = Read("tests", "Acme.Billing.Tests", "Acme.Billing.Tests.csproj");
        Assert.Contains("<ProjectReference Include=\"../../src/Acme.Billing.Site/Acme.Billing.Site.csproj\" />", tests, StringComparison.Ordinal);
        Assert.Contains("<ProjectReference Include=\"../../src/Acme.Billing.Admin/Acme.Billing.Admin.csproj\" />", tests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(App, "tests", "Acme.Billing.Tests", "Site", "SitePagesTests.cs")));
        Assert.True(File.Exists(Path.Combine(App, "tests", "Acme.Billing.Tests", "Admin", "AdminPagesTests.cs")));
        // No port of its own: run alone it takes a free one, and dev gives each its own and gives each web the Host's URL.
        foreach (var project in new[] { "Acme.Billing.Host", "Acme.Billing.Site", "Acme.Billing.Admin" })
        {
            Assert.Contains("\"applicationUrl\": \"http://127.0.0.1:0\"", Read("src", project, "Properties", "launchSettings.json"), StringComparison.Ordinal);
            Assert.Null(DevPorts.Settings(Path.Combine(App, "src", project, $"{project}.csproj")));
        }
        Assert.DoesNotContain("Platform", Read("src", "Acme.Billing.Site", "appsettings.json"), StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev, which starts its Host and gives each web its URL", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // In Levee's own section, which no MSBuild property shares, since dev sets it as an environment variable.
        Assert.Contains("builder.Configuration[\"Levee:Platform\"]", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("the Levee__Platform environment variable", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("web.UseSetting(\"Levee:Platform\", ", Read("tests", "Acme.Billing.Tests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
        // Signed in for development, with the Host authenticating what the web forwards.
        // The sign-in's fields are the app's, the claims its Host's Authentication.Principal reads: nothing of Levee's names them.
        Assert.Contains("authentication.AddLeveeDevelopmentSignIn(new(\"sub\", \"Subject\", \"ada\"), new(\"tenant\", \"Tenant\", \"acme\"));", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("http.User.FindFirstValue(\"tenant\")", Read("src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeDevelopmentSignIn();", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // Only a caller who signed in has a token to send: asking with no sign-in registered (published, before the identity
        // provider is wired) throws.
        Assert.Contains("accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync(\"access_token\")", Read("src", "Acme.Billing.Web", "ForwardCredentials.cs"), StringComparison.Ordinal);
        Assert.Contains("Published_before_the_identity_provider_is_wired_a_caller_who_didnt_sign_in_is_sent_as_no_one", Read("tests", "Acme.Billing.Tests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
        Assert.Contains("authentication.AddLeveeDevelopment();", Read("src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("app.UseAuthentication();\napp.MapLeveeOperations(Authentication.Principal);", Read("src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("(\"member\", Member member) when", Read("src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Web", "ui", "src", "elements", "acme-time.ts")));
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "ui", "src", "elements", "acme-count.ts")));
        Assert.Contains("<acme-time><time", Read("src", "Acme.Billing.Admin", "Components", "PingAnswer.razor"), StringComparison.Ordinal);
        Assert.Contains("<PageWide />", Read("src", "Acme.Billing.Site", "Components", "App.razor"), StringComparison.Ordinal);
        // A menu is the platform's popover, placed by CSS anchor positioning, with no script.
        Assert.Contains("""<button type="button" popovertarget="menu" style="anchor-name: --menu" """, Read("src", "Acme.Billing.Site", "Components", "App.razor"), StringComparison.Ordinal);
        Assert.Contains("""<nav id="menu" popover style="position-anchor: --menu" class="anchored """, Read("src", "Acme.Billing.Site", "Components", "App.razor"), StringComparison.Ordinal);
        Assert.Contains("static override readonly owns = 'children';", Read("src", "Acme.Billing.Web", "ui", "src", "elements", "acme-time.ts"), StringComparison.Ordinal);
        // A fresh web's console has no 404: the browser asks for no /favicon.ico.
        Assert.Contains("<link rel=\"icon\" href=\"data:,\" />", Read("src", "Acme.Billing.Site", "Components", "App.razor"), StringComparison.Ordinal);
        Assert.Contains(".AddHttpMessageHandler<ForwardCredentials>()", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("public sealed class ForwardCredentials", Read("src", "Acme.Billing.Web", "ForwardCredentials.cs"), StringComparison.Ordinal);
        Assert.Contains("node_modules/", Read(".gitignore"), StringComparison.Ordinal);
        Assert.Equal("packages:\n  - src/Acme.Billing.Site/ui\n  - src/Acme.Billing.Admin/ui\n", Read("pnpm-workspace.yaml"));
        Assert.Contains("dotnet levee dev ", output, StringComparison.Ordinal);
        Assert.Contains("`dotnet levee dev`", Read("AGENTS.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_web_is_the_apps_pnpm_workspace_pinned_at_its_root()
    {
        var (code, output, error) = await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal("""
            packages:
              - src/Acme.Billing.Site/ui

            """, Read("pnpm-workspace.yaml"));
        Assert.Equal($$"""
            {
              "name": "acme-billing",
              "private": true,
              "packageManager": "pnpm@{{GenerateWeb.PnpmVersion}}"
            }

            """, Read("package.json"));
        Assert.DoesNotContain("packageManager", Read("src", "Acme.Billing.Site", "ui", "package.json"), StringComparison.Ordinal);
        Assert.Contains("create  pnpm-workspace.yaml", output, StringComparison.Ordinal);
        Assert.Contains("create  package.json", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_web_joins_the_workspace_and_keeps_the_root_package_as_it_is()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        var root = Read("package.json").Replace("\"private\": true", "\"private\": true,\n  \"scripts\": {}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(App, "package.json"), root, TestContext.Current.CancellationToken);

        var (code, output, error) = await Run(App, "generate", "web", "Admin");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal("""
            packages:
              - src/Acme.Billing.Site/ui
              - src/Acme.Billing.Admin/ui

            """, Read("pnpm-workspace.yaml"));
        Assert.Equal(root, Read("package.json"));
        Assert.Contains("update  pnpm-workspace.yaml", output, StringComparison.Ordinal);
        Assert.Contains("commit pnpm-lock.yaml, at the app's root", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_shared_projects_own_packages_join_the_workspace_with_the_next_web()
    {
        await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build");
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Web", "ui", "package.json"), """{ "name": "acme-billing-web", "private": true }""",
            TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(App, "generate", "web", "Admin");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal("packages:\n  - src/Acme.Billing.Site/ui\n  - src/Acme.Billing.Web/ui\n  - src/Acme.Billing.Admin/ui\n", Read("pnpm-workspace.yaml"));
    }

    [Fact]
    public void A_workspace_of_the_apps_own_keeps_its_settings_and_its_lists_indent()
    {
        var edited = GenerateWeb.Workspace("""
            packages:
            - tools/lint
            # the webs
            onlyBuiltDependencies:
              - esbuild
            """, ["src/Acme.Billing.Site/ui", "tools/lint"], "pnpm-workspace.yaml");

        Assert.Equal("""
            packages:
            - tools/lint
            - src/Acme.Billing.Site/ui
            # the webs
            onlyBuiltDependencies:
              - esbuild

            """, edited);
    }

    [Fact]
    public void A_workspace_whose_packages_arent_a_list_it_edits_is_refused_with_its_fix()
    {
        var refused = Assert.Throws<CliException>(() => GenerateWeb.Workspace("packages: ['tools/*']\n", ["src/Acme.Billing.Site/ui"], "pnpm-workspace.yaml"));

        Assert.Contains("pnpm-workspace.yaml's packages aren't a list this edits", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_public_web_forwards_no_credentials_and_sends_its_writes_once()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);

        var (code, output, error) = await Run(App, "generate", "web", "Site", "--public");

        Assert.Equal((0, ""), (code, error));
        Assert.Contains("create  src/Acme.Billing.Web/Brand.cs", output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "ForwardCredentials.cs")));
        var program = Read("src", "Acme.Billing.Site", "Program.cs");
        Assert.Contains("options => options.IdempotencyKeys = false", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ForwardCredentials", program, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_of_an_app_whose_Host_serves_no_HTTP_is_written_with_no_sign_in()
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--surface", "mcp", "--web", "Site", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var program = Read("src", "Acme.Billing.Site", "Program.cs");
        Assert.DoesNotContain("AddLeveeDevelopmentSignIn", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ForwardCredentials", program, StringComparison.Ordinal);
        Assert.DoesNotContain("/_levee/sign-in", Read("tests", "Acme.Billing.Tests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_thats_taken_the_shared_projects_or_not_a_name_is_refused_writing_nothing()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        var before = Read("Acme.Billing.slnx");

        var taken = await Run(App, "generate", "web", "Site");
        var shared = await Run(App, "generate", "web", "Web");
        var lower = await Run(App, "generate", "web", "admin");

        Assert.Equal(1, taken.Code);
        Assert.Contains("src/Acme.Billing.Site is already there; nothing was written. Fix: name another web", taken.Error, StringComparison.Ordinal);
        Assert.Contains("is the app's shared Web project", shared.Error, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", shared.Error, StringComparison.Ordinal);
        Assert.Contains("'admin' isn't a web's name. Fix: ", lower.Error, StringComparison.Ordinal);
        Assert.Equal(before, Read("Acme.Billing.slnx"));
        Assert.False(Directory.Exists(Path.Combine(App, "src", "Acme.Billing.admin")));
    }

    [Fact]
    public async Task Outside_an_app_it_says_where_to_run_it()
    {
        var (code, _, error) = await Run(_dir, "generate", "web", "Site");

        Assert.Equal(1, code);
        Assert.Contains("isn't inside a Levee app", error, StringComparison.Ordinal);
        Assert.Contains("Fix: run it in the app's directory, or write the app with its web: dotnet levee new <Name> --web Site.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("site", "'site' isn't a web's name. Fix: ")]
    [InlineData("Web", "'Web' isn't a web's name. Fix: ")]
    public async Task New_refuses_a_web_that_isnt_a_name_before_writing_anything(string web, string said)
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--web", web, "--no-build");

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(App));
    }

    [Fact]
    public async Task New_refuses_a_web_named_twice()
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--web", "Site", "--no-build");

        Assert.Equal(1, code);
        Assert.Contains("--web Site is named twice. Fix: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_in_contracts_is_no_page_of_the_webs_own_but_generate_lives_named_next()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Contracts", "Notes.cs"), """
            using Levee;

            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView(Guid Id, string Text);

            [Operation("notes.watch", "member", Summary = "A tenant's notes as they change.")]
            public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
            {
                string IScopedOperation.ScopeKey => Tenant;
            }
            """, TestContext.Current.CancellationToken);

        var (code, output, _) = await Run(App, "generate", "web", "Site");

        Assert.Equal(0, code);
        Assert.Contains("dotnet levee generate live Notes --from WatchNotes   # a page following WatchNotes", output, StringComparison.Ordinal);
        Assert.Equal(["Home.razor"], Directory.GetFiles(Path.Combine(App, "src", "Acme.Billing.Site", "Components", "Pages")).Select(Path.GetFileName));
        Assert.DoesNotContain("Live", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_subscription_there_is_no_live_page()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);

        var web = await Run(App, "generate", "web", "Site");

        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "Components", "Pages", "Live.razor")));
        Assert.DoesNotContain("live", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dotnet levee generate live <Page> --from <Subscription>   # once Contracts has a subscription", web.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_packages_are_the_ones_LeveeWebs_sample_is_built_and_tested_with()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        using var sample = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "tests", "Levee.Web.Sample", "ui", "package.json")));
        var pinned = sample.RootElement.GetProperty("dependencies").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!, false))
            .Concat(sample.RootElement.GetProperty("devDependencies").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!, true)))
            .Order();

        Assert.Equal(pinned, GenerateWeb.UiPackages.Order());
        Assert.Equal($"pnpm@{GenerateWeb.PnpmVersion}", sample.RootElement.GetProperty("packageManager").GetString());
    }

    [Theory]
    [InlineData("Acme.Billing", "acme")]
    [InlineData("Ledger", "ledger")]
    [InlineData("Ac2me.Billing", "ac2me")]
    public void The_elements_prefix_is_the_apps_first_name(string app, string prefix) => Assert.Equal(prefix, GenerateWeb.Prefix(app));
}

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

        Assert.Equal(new[] { ("Host", false), ("Site", true) }, found.Select(r => (r.Name, r.Web)));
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
        DevPorts.Assign(chosen, flags ?? new Dictionary<string, int>(), project => settings?.GetValueOrDefault(project) is { } port and > 0 ? port : null,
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
        Assert.Contains("Site  http://localhost:5100  (moved: 5201, its port last time, was taken)", Dev.Listening(ports), StringComparison.Ordinal);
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
        Assert.Equal((5101, 5200, 2), (flags[Site.Project], flags[Host.Project], flags.Count));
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

        var commands = Dev.Commands(ports, "/app", new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Development" });

        Assert.Equal(["watch", "--project", Host.Project, "--non-interactive", "--", "--urls", "http://localhost:5200"], commands[0].Start.ArgumentList);
        Assert.False(commands[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.Equal("http://localhost:5200", commands[1].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("http://localhost:5200", commands[2].Start.Environment[Dev.PlatformVariable]);
        Assert.Equal("Development", commands[2].Start.Environment["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("--urls http://localhost:5100", string.Join(' ', commands[1].Start.ArgumentList.TakeLast(2)));
    }

    [Fact]
    public void With_no_Host_or_several_no_web_is_given_one()
    {
        var other = new Dev.Runnable("Jobs", "/app/src/Acme.Jobs/Acme.Jobs.csproj", Web: false);

        Assert.False(Dev.Commands(Assign([Site]), "/app", new Dictionary<string, string>())[0].Start.Environment.ContainsKey(Dev.PlatformVariable));
        Assert.False(Dev.Commands(Assign([Host, other, Site]), "/app", new Dictionary<string, string>())[2].Start.Environment.ContainsKey(Dev.PlatformVariable));
    }

    [Fact]
    public void A_port_its_settings_name_is_honored_and_one_its_settings_leave_to_dev_isnt()
    {
        var project = Path.Combine(_dir, "Acme.Site", "Acme.Site.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, "Acme.Site", "Properties"));
        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "https://localhost:7101;http://localhost:5101" } } }""");
        Assert.Equal(5101, DevPorts.Settings(project));

        File.WriteAllText(Path.Combine(_dir, "Acme.Site", "Properties", "launchSettings.json"),
            """{ "profiles": { "Acme.Site": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0" } } }""");
        Assert.Null(DevPorts.Settings(project));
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

        var running = Dev.RunAllAsync([("Host", Started("host")), ("Site", Started("site"))], output, stop.Token);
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

        var running = Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 0.5; exit 3")), ("Site", Shell("echo 'Now listening on: http://localhost:5100'; sleep 30"))],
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
            ("Host", Shell($"echo building; while [ ! -e {done} ]; do sleep 0.05; done; echo '{built}'; sleep 300")),
            ("Site", Shell($": {site}; echo 'Now listening on: http://localhost:5100'; sleep 300"))], output, stop.Token);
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

        var code = await Dev.RunAllAsync([("Host", Shell("echo 'Now listening on: http://localhost:5200'; sleep 30")), ("Site", Shell($"{lines}exit 3"))],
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

        var running = Dev.RunAllAsync([("Admin", broken), ("Site", crashed)], output, stop.Token);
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
