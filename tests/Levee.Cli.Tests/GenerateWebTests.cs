using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>dotnet levee generate web</c> and <c>new --web</c> write and refuse, without building; ScaffoldWebTests builds
/// what they write and runs its tests.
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
    public async Task A_web_added_to_an_app_whose_Host_reads_a_tenant_claim_signs_in_for_development_with_one()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);
        // As an app made before its caller was a member alone reads it, in a file the app has since moved into a folder.
        Directory.CreateDirectory(Path.Combine(App, "src", "Acme.Billing.Host", "Security"));
        await File.WriteAllTextAsync(Path.Combine(App, "src", "Acme.Billing.Host", "Security", "Claims.cs"),
            "internal static class Claims\n{\n    public static string? Tenant(System.Security.Claims.ClaimsPrincipal user) => user.FindFirstValue( \"tenant\" );\n}\n",
            TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(App, "generate", "web", "Admin");

        Assert.Equal((0, ""), (code, error));
        var program = Read("src", "Acme.Billing.Admin", "Program.cs");
        // Typed by every Contracts project the web references: a module's, once it references one, beside the app's.
        Assert.Contains("using Levee.Generated;\n", program, StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardCredentials>();", program, StringComparison.Ordinal);
        Assert.Contains("authentication.AddLeveeDevelopmentSignIn(new DevelopmentSignInField(\"sub\", \"Subject\", \"ada\"), new DevelopmentSignInField(\"tenant\", \"Tenant\", \"acme\"));",
            program, StringComparison.Ordinal);
        Assert.Contains("[new(\"sub\", \"ada\"), new(\"tenant\", \"acme\"), new(\"returnUrl\", \"/\")", Read("tests", "Acme.Billing.BrowserTests", "Admin", "AdminPagesTests.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_added_beside_a_browser_project_missing_a_package_adds_it_with_its_central_version()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        // A browser project from before it drove a browser: no Playwright, nor its version.
        var project = Path.Combine(App, "tests", "Acme.Billing.BrowserTests", "Acme.Billing.BrowserTests.csproj");
        await File.WriteAllTextAsync(project, Read("tests", "Acme.Billing.BrowserTests", "Acme.Billing.BrowserTests.csproj")
            .Replace("    <PackageReference Include=\"Microsoft.Playwright\" />\n", "", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        var central = Path.Combine(App, "Directory.Packages.props");
        await File.WriteAllTextAsync(central, string.Join('\n', Read("Directory.Packages.props").Split('\n').Where(l => !l.Contains("\"Microsoft.Playwright\"", StringComparison.Ordinal))),
            TestContext.Current.CancellationToken);

        var (code, _, error) = await Run(App, "generate", "web", "Admin");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal(1, Count(Read("tests", "Acme.Billing.BrowserTests", "Acme.Billing.BrowserTests.csproj"), "<PackageReference Include=\"Microsoft.Playwright\" />"));
        Assert.Equal(1, Count(Read("Directory.Packages.props"), "<PackageVersion Include=\"Microsoft.Playwright\" "));
    }

    [Fact]
    public async Task Two_browser_projects_neither_the_apps_refuse_a_webs_tests_and_nothing_else()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        var browser = Path.Combine(App, "tests", "Acme.Billing.BrowserTests");
        foreach (var other in new[] { "Acme.Billing.Pages", "Acme.Billing.Clicks" })
        {
            Directory.CreateDirectory(Path.Combine(App, "tests", other));
            File.Copy(Path.Combine(browser, "Acme.Billing.BrowserTests.csproj"), Path.Combine(App, "tests", other, $"{other}.csproj"));
            await File.WriteAllTextAsync(Path.Combine(App, "Acme.Billing.slnx"), Read("Acme.Billing.slnx")
                .Replace("</Solution>", $"  <Project Path=\"tests/{other}/{other}.csproj\" />\n</Solution>", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        }
        await File.WriteAllTextAsync(Path.Combine(App, "Acme.Billing.slnx"), Read("Acme.Billing.slnx")
            .Replace("    <Project Path=\"tests/Acme.Billing.BrowserTests/Acme.Billing.BrowserTests.csproj\" />\n", "", StringComparison.Ordinal), TestContext.Current.CancellationToken);
        Directory.Delete(browser, recursive: true);

        var refused = await Run(App, "generate", "web", "Admin");
        // A subscription's operation names a live page as its next step, reading the app's webs: written, not refused.
        var subscription = await Run(App, "generate", "operation", "notes.watch", "WatchNotes", "--access", "member", "--summary", "Watches notes.",
            "--scoped-by", "Tenant", "--subscription", "--result", "NoteView");

        Assert.Equal(1, refused.Code);
        Assert.Contains("The app has 2 BrowserTest projects", refused.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "src", "Acme.Billing.Admin")));
        Assert.Equal((0, ""), (subscription.Code, subscription.Error));
    }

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
        var tests = Read("tests", "Acme.Billing.BrowserTests", "Acme.Billing.BrowserTests.csproj");
        Assert.Contains("<ProjectReference Include=\"../../src/Acme.Billing.Site/Acme.Billing.Site.csproj\" />", tests, StringComparison.Ordinal);
        Assert.Contains("<ProjectReference Include=\"../../src/Acme.Billing.Admin/Acme.Billing.Admin.csproj\" />", tests, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(App, "tests", "Acme.Billing.BrowserTests", "Site", "SitePagesTests.cs")));
        Assert.True(File.Exists(Path.Combine(App, "tests", "Acme.Billing.BrowserTests", "Admin", "AdminPagesTests.cs")));
        // No port of its own: run alone it takes a free one, and dev gives each its own and gives each web the Host's URL.
        foreach (var project in new[] { "Acme.Billing.Host", "Acme.Billing.Site", "Acme.Billing.Admin" })
        {
            Assert.Contains("\"applicationUrl\": \"http://127.0.0.1:0\"", Read("src", project, "Properties", "launchSettings.json"), StringComparison.Ordinal);
            Assert.Null(DevPorts.Settings(Path.Combine(App, "src", project, $"{project}.csproj")));
        }
        Assert.DoesNotContain("Platform", Read("src", "Acme.Billing.Site", "appsettings.json"), StringComparison.Ordinal);
        // True of a web dev runs beside several Hosts too, where dev gives it none.
        Assert.Contains("dotnet levee dev sets it where it runs one Host that listens, and says why where it runs several.", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("run the app with dotnet levee dev", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // In Levee's own section, which no MSBuild property shares, since dev sets it as an environment variable.
        Assert.Contains("builder.Configuration[\"Levee:Platform\"]", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("the Levee__Platform environment variable", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("web.UseSetting(\"Levee:Platform\", ", Read("tests", "Acme.Billing.BrowserTests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
        // Signed in for development, with the Host authenticating what the web forwards.
        // The sign-in's fields are the app's, the claims its Host's Authentication.Principal reads: nothing of Levee's names them.
        Assert.Contains("authentication.AddLeveeDevelopmentSignIn(new DevelopmentSignInField(\"sub\", \"Subject\", \"ada\"));", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("user.FindFirstValue(\"sub\")", Read("src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("FindFirstValue(\"tenant\")", Read("src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeDevelopmentSignIn();", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // Outside Development, the identity provider, the session's tokens kept.
        Assert.Contains("authentication.AddLeveeSignIn(builder.Configuration);", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeSignIn();", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // Only a caller who signed in has a token to send: asking with no sign-in registered (published, before the identity
        // provider is wired) throws.
        Assert.Contains("accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync(\"access_token\")", Read("src", "Acme.Billing.Web", "ForwardCredentials.cs"), StringComparison.Ordinal);
        Assert.Contains("Published_before_the_identity_provider_is_wired_a_caller_who_didnt_sign_in_is_sent_as_no_one", Read("tests", "Acme.Billing.BrowserTests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
        Assert.Contains("authentication.AddLeveeDevelopment();", Read("src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        // Registered in Development alone: elsewhere the Host starts with no scheme, never refused.
        Assert.Contains("it has no scheme: every caller is anonymous, and only what anyone may run answers.", Read("src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("app.UseAuthentication();\napp.MapLeveeOperations(http => Authentication.Principal(http.User));", Read("src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("(\"member\", Member) => null,", Read("src", "Acme.Billing.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Web", "ui", "src", "elements", "acme-time.ts")));
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "ui", "src", "elements", "acme-count.ts")));
        Assert.Contains("<acme-time><time", Read("src", "Acme.Billing.Admin", "Components", "PingAnswer.razor"), StringComparison.Ordinal);
        Assert.Contains("<PageWide />", Read("src", "Acme.Billing.Site", "Components", "Shell.razor"), StringComparison.Ordinal);
        Assert.Equal("<Shell><Routes /></Shell>\n", Read("src", "Acme.Billing.Site", "Components", "App.razor"));
        // Every page a person reads is the web's own, named where it composes; its paths are Levee's plain defaults.
        Assert.Contains("""
            builder.Services.AddLeveeWeb(o =>
            {
                o.Pages.SignOut<SignOut>();
                o.Pages.SignInFailed<SignInFailed>();
                o.Pages.SessionUnavailable<SessionUnavailable>();
                o.Pages.DevelopmentSignIn<DevelopmentSignIn>();
            });
            """, Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        // A page of links alone renders the layout Plain, as the docs' pages do.
        foreach (var (page, shell) in new[] { ("SignOut", "<Shell Plain=\"@(State.Continue is not null)\">"), ("SignInFailed", "<Shell Plain=\"true\">"),
            ("SessionUnavailable", "<Shell Plain=\"true\">"), ("DevelopmentSignIn", "<Shell>") })
        {
            var component = Read("src", "Acme.Billing.Site", "Components", $"{page}.razor");
            Assert.StartsWith($"@inherits LeveePage<{page}State>\n{shell}", component, StringComparison.Ordinal);
        }
        // A page the docs write (a consent's refusal among them) pasted into this web: each attribute it gives the layout is
        // one of the layout's parameters, or every render of it fails as it runs (Blazor matches them only then).
        var parameters = System.Text.RegularExpressions.Regex.Matches(Read("src", "Acme.Billing.Site", "Components", "Shell.razor"),
            @"\[Parameter\] public [^ ]+ (\w+) \{").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var given = Directory.GetFiles(Path.Combine(BriefTests.Repo, "docs"), "*.md")
            .SelectMany(doc => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(doc), @"<Shell\b([^>]*)>")
                .SelectMany(m => System.Text.RegularExpressions.Regex.Matches(m.Groups[1].Value, @"\s([\w-]+)\s*=\s*""").Select(a => (Doc: Path.GetFileName(doc), a.Groups[1].Value))))
            .ToList();
        Assert.Contains(given, g => g is ("connections.md", "Plain"));
        Assert.All(given, g => Assert.True(parameters.Contains(g.Value), $"{g.Doc} gives <Shell> {g.Value}, which the scaffold's Shell doesn't declare."));
        Assert.Contains("<a href=\"@State.TryAgain\" data-no-prefetch", Read("src", "Acme.Billing.Site", "Components", "SignInFailed.razor"), StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories), f => !f.Contains("node_modules", StringComparison.Ordinal)
            && File.ReadAllText(f).Contains("_levee", StringComparison.Ordinal));
        // A menu is the platform's popover, placed by CSS anchor positioning, with no script.
        Assert.Contains("""<button type="button" popovertarget="menu" style="anchor-name: --menu" """, Read("src", "Acme.Billing.Site", "Components", "Shell.razor"), StringComparison.Ordinal);
        Assert.Contains("""<nav id="menu" popover style="position-anchor: --menu" class="anchored """, Read("src", "Acme.Billing.Site", "Components", "Shell.razor"), StringComparison.Ordinal);
        Assert.Contains("static override readonly owns = 'children';", Read("src", "Acme.Billing.Web", "ui", "src", "elements", "acme-time.ts"), StringComparison.Ordinal);
        // A fresh web's console has no 404: the browser asks for no /favicon.ico.
        Assert.Contains("<link rel=\"icon\" href=\"data:,\" />", Read("src", "Acme.Billing.Site", "Components", "Shell.razor"), StringComparison.Ordinal);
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
        Assert.Contains("builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform, options => options.IdempotencyKeys = false);", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ForwardCredentials", program, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_of_an_app_whose_Host_serves_no_HTTP_is_written_with_no_sign_in()
    {
        var (code, _, error) = await Run(_dir, "new", "Acme.Billing", "--surface", "mcp", "--web", "Site", "--no-build");

        Assert.Equal((0, ""), (code, error));
        var program = Read("src", "Acme.Billing.Site", "Program.cs");
        Assert.DoesNotContain("AddLeveeDevelopmentSignIn", program, StringComparison.Ordinal);
        Assert.DoesNotContain("AddLeveeSignIn", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ForwardCredentials", program, StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddLeveeWeb();", program, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "Components", "SignOut.razor")));
        Assert.DoesNotContain("/sign-in", Read("tests", "Acme.Billing.BrowserTests", "Site", "SitePagesTests.cs"), StringComparison.Ordinal);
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
        Assert.DoesNotMatch(@"app\.Map\w*Live\(\);", Read("src", "Acme.Billing.Site", "Program.cs"));
    }

    [Fact]
    public async Task Without_a_subscription_there_is_no_live_page()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--no-build")).Code);

        var web = await Run(App, "generate", "web", "Site");

        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Site", "Components", "Pages", "Live.razor")));
        Assert.DoesNotMatch(@"app\.Map\w*Live\(\);", Read("src", "Acme.Billing.Site", "Program.cs"));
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
        using var sample = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "tests", "Fixtures", "Levee.Web.Sample", "ui", "package.json")));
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

    [Fact]
    public async Task A_web_generated_for_a_host_that_serves_levee_identitys_host_side_signs_in_through_it_everywhere()
    {
        Assert.Equal(0, (await Run(_dir, "new", "Acme.Billing", "--web", "Site", "--no-build")).Code);
        var host = Path.Combine(App, "src", "Acme.Billing.Host", "Acme.Billing.Host.csproj");
        var csproj = File.ReadAllText(host);
        Assert.Contains("<PackageReference Include=\"Levee.AspNetCore\" />", csproj, StringComparison.Ordinal);
        File.WriteAllText(host, csproj.Replace("<PackageReference Include=\"Levee.AspNetCore\" />",
            "<PackageReference Include=\"Levee.AspNetCore\" />\n    <PackageReference Include=\"Levee.Identity.Host\" />", StringComparison.Ordinal));

        var (code, _, error) = await Run(App, "generate", "web", "Portal");
        var (publicCode, _, _) = await Run(App, "generate", "web", "Docs", "--public");

        Assert.Equal((0, ""), (code, error));
        Assert.Equal(0, publicCode);
        var program = Read("src", "Acme.Billing.Portal", "Program.cs");
        Assert.Contains("using Levee.Generated;\n", program, StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardCredentials>();", program, StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);", program, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeSignIn();", program, StringComparison.Ordinal);
        Assert.DoesNotContain("DevelopmentSignIn", program, StringComparison.Ordinal);
        Assert.Contains("    o.Pages.SessionUnavailable<SessionUnavailable>();\n});", program, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(App, "src", "Acme.Billing.Portal", "Components", "SignInFailed.razor")));
        Assert.False(File.Exists(Path.Combine(App, "src", "Acme.Billing.Portal", "Components", "DevelopmentSignIn.razor")));
        var tests = Read("tests", "Acme.Billing.BrowserTests", "Portal", "PortalPagesTests.cs");
        Assert.Contains("using Levee.Testing;", tests, StringComparison.Ordinal);
        Assert.Contains("        web.UseSetting(\"Identity:Authority\", \"https://identity.test/\");\n", tests, StringComparison.Ordinal);
        Assert.Contains("await LeveeWebSession.CookieAsync(_web.Services, \"the-callers-token\", (\"sub\", \"ada\"), (\"levee_caller\", \"person\"))", tests, StringComparison.Ordinal);
        Assert.DoesNotContain("/sign-in", tests, StringComparison.Ordinal);
        // The web written before the Host took sign-in's Host side keeps Development's stand-in; a public one signs no one in.
        Assert.Contains("AddLeveeDevelopmentSignIn", Read("src", "Acme.Billing.Site", "Program.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("AddLeveeSignIn", Read("src", "Acme.Billing.Docs", "Program.cs"), StringComparison.Ordinal);
    }
}
