using System.Globalization;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate web</c>: a web of the app, a process serving pages that reaches the platform only through its
/// typed client, with its Vite project, an element, a page sending one operation, a form answering a 422, and a test
/// rendering them; and, with the first, the app's shared Web project (the theme, the page-wide elements, the elements every
/// web shows). <c>new --web</c> writes each of its webs through this; a live page is <c>generate live</c>'s, the one template.
/// </summary>
internal static partial class GenerateWeb
{
    public const string Command = "generate web";

    /// <summary>The app's shared Web project's own name, beside its webs (src/Acme.Billing.Web).</summary>
    private const string Shared = "Web";

    /// <summary>The pnpm the app's root package.json pins: corepack runs that one, and a pnpm of another version switches to it.</summary>
    internal const string PnpmVersion = "10.34.9";

    /// <summary>A web's Vite project's packages, as Levee.Web's sample pins them; Levee's own come from its package, never npm.</summary>
    /// <summary>
    /// What a project run alone (dotnet run, dotnet watch) listens on: a free port, which it logs. dotnet levee dev gives each
    /// its own instead, and remembers it.
    /// </summary>
    internal const string LaunchUrl = "http://127.0.0.1:0";

    internal static readonly IReadOnlyList<(string Name, string Version, bool Dev)> UiPackages =
    [
        ("htmx-ext-sse", "2.2.4", false),
        ("htmx.org", "2.0.11", false),
        ("idiomorph", "0.8.0", false),
        ("@tailwindcss/vite", "4.3.5", true),
        ("tailwindcss", "4.3.5", true),
        ("typescript", "5.9.3", true),
        ("vite", "8.3.5", true),
    ];

    public static Task<int> RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var name = args.Positional(1, "the web's name, as Site or Admin");
        var app = WebApp.Find(workingDirectory, name);
        var written = Write(app, name, args.Flag("public"), output);
        var tests = $"\n  dotnet test --filter {Files.RootNamespace(app.Tests)}.{name}   # its pages, rendered against a platform stubbed on the wire";
        var webs = app.Webs().Count;
        output.WriteLine($"""

            {name} is written: src/{app.Name}.{name}{(written.Shared ? $", and src/{app.Name}.{Shared}, what the app's webs share (the theme, the handler forwarding credentials, the page-wide elements, shared elements)" : "")}. Next:
              dotnet build                       # copies Levee's runtime and Vite plugin into the web's ui/.levee
              dotnet levee dev                   # every Host and web at once under dotnet watch, each web's Vite with it{tests}
              {GenerateLive.Hint(app, webs > 1 ? name : null)}
            Its Vite project installs on its first run, with the app's other webs (one pnpm workspace; Node.js 20.19 or 22.12 and later, and pnpm or corepack): commit pnpm-lock.yaml, at the app's root, which dotnet publish installs from.
            """);
        return Task.FromResult(0);
    }

    internal sealed record Written(bool Shared);

    /// <summary>The platform on the wire, as every web's tests stub it: written with the first, never rewritten.</summary>
    internal static string Stub(string tests) => Web.Stub(tests);

    /// <summary>Plans the web and writes it, every file at once: one already there refuses it all before anything is written.</summary>
    internal static Written Write(WebApp app, string name, bool isPublic, TextWriter output)
    {
        var plan = new GenerateAdapter.Plan(app.Root);
        var shared = Plan(plan, app, name, isPublic);
        if (plan.Kept.Count > 0)
        {
            throw new CliException($"{plan.Display(plan.Kept[0])} is already there; nothing was written. Fix: name another web, or move what's there aside.");
        }
        plan.Write();
        foreach (var change in plan.Changes)
        {
            output.WriteLine($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        return new(shared);
    }

    /// <summary>Every file the web writes and every edit it makes; whether it writes the shared project too.</summary>
    internal static bool Plan(GenerateAdapter.Plan plan, WebApp app, string name, bool isPublic)
    {
        var shared = Path.Combine(app.Root, "src", $"{app.Name}.{Shared}", $"{app.Name}.{Shared}.csproj");
        var writesShared = !File.Exists(shared);
        var prefix = Prefix(app.Name);
        var sharedTime = writesShared || File.Exists(Path.Combine(Path.GetDirectoryName(shared)!, "ui", "src", "elements", $"{prefix}-time.ts"));
        var central = GenerateAdapter.Central(app.Solution, app.Root);
        var version = central is null ? GenerateAdapter.LeveeVersion(File.ReadAllText(app.Contracts)) : null;
        // An app whose Host serves sign-in (Levee.Identity's Host side): the web signs in through it everywhere, Development too.
        var signsIn = !isPublic && Files.ProjectsOf(app.Root, "Host").Any(ServesSignIn);
        // An app made before its caller was a member alone reads a tenant claim too: its new web's Development sign-in asks for it.
        var readsTenant = !isPublic && !signsIn && Files.ProjectsOf(app.Root, "Host").Concat(Files.ProjectsOf(app.Root, "Composition"))
            .SelectMany(p => Directory.EnumerateFiles(Path.GetDirectoryName(p)!, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(Path.GetDirectoryName(p)!, f).Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj")))
            .Any(f => TenantClaim().IsMatch(File.ReadAllText(f)));
        var web = new Web(app, name, prefix, isPublic, sharedTime, version, signsIn, readsTenant);

        foreach (var (path, content) in writesShared ? SharedFiles(app, prefix, version) : [])
        {
            plan.Create(Path.Combine(app.Root, path), content);
        }
        // A shared project from before it held the handler gets it with the first web that forwards credentials.
        var forward = Path.Combine(Path.GetDirectoryName(shared)!, "ForwardCredentials.cs");
        if (!writesShared && !isPublic && !File.Exists(forward))
        {
            plan.Create(forward, ForwardCredentials(app));
        }
        foreach (var (path, content) in web.Content())
        {
            plan.Create(Path.Combine(app.Root, path), content);
        }
        // Where the app's Tool registers its webs from its Development settings, as new --sign-in writes it: this web's client
        // there, and the same in the web's own, so dev signs it in with no setting of anyone's.
        if (signsIn && Files.ProjectsOf(app.Root, "Tool").Select(t => Path.Combine(Path.GetDirectoryName(t)!, NewApp.DevelopmentSettings))
                .Select(f => (File: f, Client: File.Exists(f) ? WebClients.Of(File.ReadAllText(f), name) : null))
                .FirstOrDefault(t => t.Client is not null) is { Client: var (settings, id, secret) } clients)
        {
            if (settings != File.ReadAllText(clients.File))
            {
                plan.Edit(clients.File, text => WebClients.With(text, name) ?? text);
            }
            // A client the app set there already is the web's as the app set it; one it set without an id or secret, its to finish.
            if (id is { Length: > 0 } && secret is { Length: > 0 })
            {
                plan.Create(Path.Combine(app.Root, "src", $"{app.Name}.{name}", NewApp.DevelopmentSettings), WebClients.Web(id, secret));
            }
        }
        if (!app.Solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"{Path.GetFileName(app.Solution)} is a .sln, and a web is added to the app's .slnx; nothing was written. "
                + $"Fix: dotnet sln {Path.GetFileName(app.Solution)} migrate, which writes its .slnx, then remove the .sln.");
        }
        plan.Edit(app.Solution, text => AddToSolution(text, [.. writesShared ? [$"src/{app.Name}.{Shared}/{app.Name}.{Shared}.csproj"] : Array.Empty<string>(),
            $"src/{app.Name}.{name}/{app.Name}.{name}.csproj"]));
        if (central is not null)
        {
            plan.Edit(central, text => GenerateAdapter.AddPackageVersion(GenerateAdapter.AddPackageVersion(text, "Levee.Web"), "Levee.Client"));
        }
        var browser = BrowserTests(plan, app, signsIn);
        plan.Edit(browser, text => GenerateAdapter.AddItem(text, "ProjectReference",
            $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(browser)!, Path.Combine(app.Root, "src", $"{app.Name}.{name}", $"{app.Name}.{name}.csproj"))}" />"""));
        var tests = Path.GetDirectoryName(browser)!;
        // Shared by every web's tests, and the app's own once written: never refused, never rewritten.
        if (Path.Combine(tests, "Webs", "StubPlatform.cs") is var stub && !File.Exists(stub))
        {
            plan.Create(stub, Web.Stub(Files.RootNamespace(browser)));
        }
        plan.Create(Path.Combine(tests, name, $"{name}PagesTests.cs"), web.Tests(Files.RootNamespace(browser)));
        plan.Create(Path.Combine(tests, name, $"{name}BrowserTests.cs"), web.BrowserTests(Files.RootNamespace(browser)));
        var uis = new[] { Path.Combine(Path.GetDirectoryName(shared)!, "ui") }.Where(ui => File.Exists(Path.Combine(ui, "package.json")))
            .Select(ui => Relative(app.Root, ui)).Append($"src/{app.Name}.{name}/ui").ToList();
        var workspace = Path.Combine(app.Root, "pnpm-workspace.yaml");
        if (File.Exists(workspace))
        {
            plan.Edit(workspace, text => Workspace(text, uis, plan.Display(workspace)));
        }
        else
        {
            plan.Create(workspace, Workspace("", uis, plan.Display(workspace)));
        }
        if (!File.Exists(Path.Combine(app.Root, "package.json")))
        {
            plan.Create(Path.Combine(app.Root, "package.json"), $$"""
                {
                  "name": "{{app.Name.ToLowerInvariant().Replace('.', '-')}}",
                  "private": true,
                  "packageManager": "pnpm@{{PnpmVersion}}"
                }

                """);
        }
        var ignore = Path.Combine(app.Root, ".gitignore");
        if (File.Exists(ignore))
        {
            plan.Edit(ignore, text => Ignored(text, "node_modules/", "wwwroot/dist/"));
        }
        return writesShared;
    }

    /// <summary>The app's element prefix: its first name, lowercased (Acme.Billing's elements are acme-*).</summary>
    internal static string Prefix(string app)
    {
        var first = new string([.. app.Split('.')[0].ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return first.Length > 0 && char.IsAsciiLetterLower(first[0]) ? first : "x";
    }

    /// <summary>
    /// Whether a Host's project references sign-in's Host side, as an item of its own: never a comment or a property naming it,
    /// and never the module alone (Levee.Identity), which every root composing the app's context references, a worker's too.
    /// </summary>
    internal static bool ServesSignIn(string hostProject) =>
        System.Xml.Linq.XDocument.Load(hostProject).Descendants().Any(e => e.Name.LocalName is "PackageReference" or "ProjectReference"
            && e.Attribute("Include")?.Value is { } include
            && (string.Equals(include, DevDatabase.IdentityHostSide, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) == DevDatabase.IdentityHostSide));

    /// <summary>
    /// The app's BrowserTest project, where a web's tests are written: planned with the first web's (or the first a generator
    /// writes into an app made before tests were split), beside the app's unit and pipeline projects, in its solution.
    /// </summary>
    internal static string BrowserTests(GenerateAdapter.Plan plan, WebApp app, bool signsIn)
    {
        if (app.TestsUnclear is { } unclear)
        {
            throw new CliException(unclear);
        }
        if (!File.Exists(app.Tests) && !app.Solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"{Path.GetFileName(app.Solution)} is a .sln, and the webs' tests' project is added to the app's .slnx; nothing was written. "
                + $"Fix: dotnet sln {Path.GetFileName(app.Solution)} migrate, which writes its .slnx, then remove the .sln.");
        }
        var central = GenerateAdapter.Central(app.Solution, app.Root);
        var levee = GenerateAdapter.LeveeVersion(File.ReadAllText(app.Contracts));
        // Without central package management, each reference names its version, as the app's other projects' do.
        string Reference(string package) => central is not null ? $"""<PackageReference Include="{package}" />"""
            : $"""<PackageReference Include="{package}" Version="{(package == "Levee.Testing" ? levee : NewApp.TestPackages.Single(p => p.Package == package).Version)}" />""";
        List<string> packages = [.. signsIn ? ["Levee.Testing"] : Array.Empty<string>(), .. NewApp.TestPackages.Select(p => p.Package)];
        if (!File.Exists(app.Tests))
        {
            plan.Create(app.Tests, NewApp.Project("BrowserTest", test: true));
            plan.Edit(app.Solution, text => AddToTests(text, Relative(app.Root, app.Tests)));
        }
        var there = File.Exists(app.Tests) ? File.ReadAllText(app.Tests) : "";
        foreach (var package in packages.Where(p => !there.Contains($"\"{p}\"", StringComparison.Ordinal)))
        {
            plan.Edit(app.Tests, text => GenerateAdapter.AddItem(text, "PackageReference", Reference(package)));
            // A reference central package management can't version fails the restore, so each one added has its version.
            if (central is not null)
            {
                plan.Edit(central, text => package == "Levee.Testing" ? GenerateAdapter.AddPackageVersion(text, package)
                    : text.Contains($"""<PackageVersion Include="{package}" """, StringComparison.Ordinal) ? text
                    : GenerateAdapter.AddItem(text, "PackageVersion", $"""<PackageVersion Include="{package}" Version="{NewApp.TestPackages.Single(p => p.Package == package).Version}" />"""));
            }
        }
        return app.Tests;
    }

    /// <summary>The project listed after the solution's last test project, or in a /tests/ folder of its own.</summary>
    private static string AddToTests(string text, string project)
    {
        if (text.Contains($"\"{project}\"", StringComparison.Ordinal))
        {
            return text;
        }
        if (TestProject().Matches(text) is { Count: > 0 } lines)
        {
            return text.Insert(lines[^1].Index + lines[^1].Length, $"{lines[^1].Groups["indent"].Value}<Project Path=\"{project}\" />\n");
        }
        var end = text.LastIndexOf("</Solution>", StringComparison.Ordinal);
        return end < 0 ? text : text.Insert(end, $"  <Folder Name=\"/tests/\">\n    <Project Path=\"{project}\" />\n  </Folder>\n");
    }

    internal static string AddToSolution(string text, IReadOnlyList<string> projects)
    {
        foreach (var project in projects.Where(p => !text.Contains($"\"{p}\"", StringComparison.Ordinal)))
        {
            var lines = SourceProject().Matches(text);
            if (lines.Count == 0)
            {
                var end = text.LastIndexOf("</Solution>", StringComparison.Ordinal);
                text = end < 0 ? text : text.Insert(end, $"  <Project Path=\"{project}\" />\n");
                continue;
            }
            var last = lines[^1];
            text = text.Insert(last.Index + last.Length, $"{last.Groups["indent"].Value}<Project Path=\"{project}\" />\n");
        }
        return text;
    }

    /// <summary>
    /// The app's pnpm workspace with each of <paramref name="packages"/> in it: its webs' ui/ (and the shared project's, with
    /// a package.json of its own), so one install at the root, from one lockfile, is every web's.
    /// </summary>
    internal static string Workspace(string text, IReadOnlyList<string> packages, string display)
    {
        var lines = text.Length == 0 ? [] : text.TrimEnd('\n').Split('\n').ToList();
        var key = lines.FindIndex(l => l.StartsWith("packages:", StringComparison.Ordinal));
        if (key >= 0 && lines[key].Trim() != "packages:")
        {
            throw new CliException($"{display}'s packages aren't a list this edits; nothing was written. Fix: write them one per line under packages: (- path), or add {string.Join(" and ", packages)} by hand.");
        }
        if (key < 0)
        {
            lines.Add("packages:");
            key = lines.Count - 1;
        }
        var end = key + 1;
        while (end < lines.Count && (lines[end].StartsWith(' ') || lines[end].StartsWith('-') || lines[end].Trim().Length == 0))
        {
            end++;
        }
        var items = lines[(key + 1)..end].Where(l => l.TrimStart().StartsWith('-')).ToList();
        var listed = items.Select(l => l.TrimStart()[1..].Trim().Trim('"', '\'')).ToHashSet(StringComparer.Ordinal);
        var indent = items.Count > 0 ? items[0][..(items[0].Length - items[0].TrimStart().Length)] : "  ";
        while (end > key + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }
        lines.InsertRange(end, packages.Where(p => !listed.Contains(p)).Select(p => $"{indent}- {p}"));
        return string.Join('\n', lines) + "\n";
    }

    private static string Ignored(string text, params string[] patterns)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = patterns.Where(p => !lines.Contains(p)).ToList();
        if (missing.Count == 0)
        {
            return text;
        }
        var separator = text.Length == 0 || text.EndsWith('\n') ? "" : "\n";
        return $"{text}{separator}{string.Join("", missing.Select(p => p + "\n"))}";
    }

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace(Path.DirectorySeparatorChar, '/');

    private static string Package(string name, string? version) =>
        version is null ? $"""    <PackageReference Include="{name}" />""" : $"""    <PackageReference Include="{name}" Version="{version}" />""";

    /// <summary>The app's shared Web project: a Razor library every web references, never a process of its own.</summary>
    private static Dictionary<string, string> SharedFiles(WebApp app, string prefix, string? version)
    {
        var dir = $"src/{app.Name}.{Shared}";
        var ns = $"{app.Name}.{Shared}";
        return new()
        {
            [$"{dir}/{app.Name}.{Shared}.csproj"] = $"""
                <Project Sdk="Microsoft.NET.Sdk.Razor">
                  <PropertyGroup>
                    <LeveeRole>Web</LeveeRole>
                  </PropertyGroup>
                  <ItemGroup>
                {Package("Levee.Web", version)}
                  </ItemGroup>
                </Project>

                """,
            [$"{dir}/ForwardCredentials.cs"] = ForwardCredentials(app),
            [$"{dir}/Brand.cs"] = $$"""
                using Levee.Web;

                namespace {{ns}};

                /// <summary>
                /// The brand every web of the app is styled by: each role's value, which <c>&lt;ThemeVariables&gt;</c> emits as CSS variables,
                /// so one stylesheet serves every web. Markup names a role (bg-primary), never a color.
                /// </summary>
                public static class Brand
                {
                    public static LeveeTheme Theme { get; } = new()
                    {
                        Background = new ThemeColor("#ffffff", "#0b0b0f"),
                        Foreground = new ThemeColor("#111827", "#f3f4f6"),
                        Muted = new ThemeColor("#f3f4f6", "#1f2937"),
                        MutedForeground = new ThemeColor("#6b7280", "#9ca3af"),
                        Card = new ThemeColor("#ffffff", "#111827"),
                        CardForeground = new ThemeColor("#111827", "#f3f4f6"),
                        Primary = "#4f46e5",
                        PrimaryForeground = "#ffffff",
                        Secondary = new ThemeColor("#e5e7eb", "#374151"),
                        SecondaryForeground = new ThemeColor("#111827", "#f3f4f6"),
                        Accent = new ThemeColor("#eef2ff", "#312e81"),
                        AccentForeground = new ThemeColor("#3730a3", "#e0e7ff"),
                        Destructive = "#b91c1c",
                        DestructiveForeground = "#ffffff",
                        Border = new ThemeColor("#e5e7eb", "#374151"),
                        Input = new ThemeColor("#d1d5db", "#4b5563"),
                        Ring = "#6366f1",
                        RadiusControl = "0.5rem",
                        RadiusCard = "0.75rem",
                        FontSans = "ui-sans-serif, system-ui, sans-serif",
                    };
                }

                """,
            [$"{dir}/Components/_Imports.razor"] = """
                @using Microsoft.AspNetCore.Components.Web

                """,
            [$"{dir}/Components/PageWide.razor"] = """
                @* What every page shows, after its content in each web's layout: a toast the server sends, a failure htmx met, focus after a swap. *@
                <levee-toasts class="block">
                    <ol data-toasts aria-live="polite" class="fixed bottom-4 right-4 flex flex-col gap-2"></ol>
                    <template><li data-toast role="status" class="flex items-center gap-2 rounded-card bg-card p-4 text-card-foreground shadow-card"><span data-slot="message"></span><button type="button" data-dismiss class="text-muted-foreground">Dismiss</button></li></template>
                </levee-toasts>
                <levee-failure class="block">
                    <div data-failure hidden role="alert" class="fixed bottom-4 left-4 flex flex-col gap-2 rounded-card bg-destructive p-4 text-destructive-foreground">
                        <p data-slot="message">Something went wrong. Try again.</p>
                        <small data-slot="trace"></small>
                        <button type="button" data-dismiss>Dismiss</button>
                    </div>
                </levee-failure>
                <levee-focus></levee-focus>

                """,
            [$"{dir}/ui/src/elements/{prefix}-time.ts"] = $$"""
                import { LeveeElement } from 'levee';

                /**
                 * A time the server rendered in UTC, shown in the reader's own zone and language:
                 * <{{prefix}}-time><time datetime="2026-11-29T09:00:00Z">2026-11-29 09:00:00Z</time></{{prefix}}-time>.
                 */
                export default class {{Class(prefix + "-time")}} extends LeveeElement {
                  // It rewrites the server's text, so a morph that brings a list up to date leaves what it wrote.
                  static override readonly owns = 'children';

                  protected connected(): void {
                    const time = this.querySelector('time');
                    if (time === null) return;
                    const at = new Date(time.dateTime);
                    if (!Number.isNaN(at.getTime())) time.textContent = at.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
                  }
                }

                """,
        };
    }

    private static string ForwardCredentials(WebApp app) => $$"""
        using System.Net.Http.Headers;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Http;

        namespace {{app.Name}}.{{Shared}};

        /// <summary>
        /// The page's caller on each platform call, for every web that signs in: the access token their sign-in saved goes with
        /// it as a bearer token, which the Host authenticates, so the platform makes the principal and no web decides who anyone
        /// is. Development's sign-in saves one the Host's Development authentication reads; the app's own (a cookie with OpenID
        /// Connect, SaveTokens) saves its identity provider's, which the Host's JwtBearer validates. A caller who didn't sign in
        /// is sent as no one, for what anyone may do.
        /// </summary>
        public sealed class ForwardCredentials(IHttpContextAccessor accessor) : DelegatingHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                ArgumentNullException.ThrowIfNull(request);
                // Asked only of a caller who signed in: with no sign-in registered (published before the identity provider is
                // wired), asking at all throws.
                if (accessor.HttpContext is { User.Identity.IsAuthenticated: true } http && await http.GetTokenAsync("access_token") is { Length: > 0 } token)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }
                return await base.SendAsync(request, cancellationToken);
            }
        }

        """;

    private static string Class(string tag) => string.Concat(tag.Split('-').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    /// <summary>One web's files, its test's and the platform stub its tests share.</summary>
    private sealed record Web(WebApp App, string Name, string Prefix, bool Public, bool SharedTime, string? Version, bool SignsIn, bool ReadsTenant)
    {
        private string Project => $"{App.Name}.{Name}";

        private string Dir => $"src/{Project}";

        private string Contracts => Files.RootNamespace(App.Contracts);

        private string Time(string at)
        {
            var time = $"""<time datetime="@({at}.ToString("O", CultureInfo.InvariantCulture))">@({at}.ToString("u", CultureInfo.InvariantCulture))</time>""";
            return SharedTime ? $"<{Prefix}-time>{time}</{Prefix}-time>" : time;
        }

        public Dictionary<string, string> Content()
        {
            var shared = $"{App.Name}.{Shared}";
            var files = new Dictionary<string, string>
            {
                [$"{Dir}/{Project}.csproj"] = $"""
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup>
                        <LeveeRole>Web</LeveeRole>
                      </PropertyGroup>
                      <ItemGroup>
                        <ProjectReference Include="{Relative(Path.Combine(App.Root, Dir), App.Contracts)}" />
                        <ProjectReference Include="../{shared}/{shared}.csproj" />
                    {Package("Levee.Client", Version)}
                    {Package("Levee.Web", Version)}
                      </ItemGroup>
                    </Project>

                    """,
                [$"{Dir}/Program.cs"] = Program(),
                [$"{Dir}/Entry.cs"] = $$"""
                    namespace {{Project}};

                    /// <summary>The web, for a test's <c>WebApplicationFactory&lt;Entry&gt;</c>: every web app's top-level <c>Program</c> is public and unnamespaced, so a second's would be ambiguous.</summary>
                    public sealed class Entry;

                    """,
                [$"{Dir}/appsettings.json"] = $$"""
                    {
                      "Logging": {
                        "LogLevel": {
                          "Default": "Information",
                          "Microsoft.AspNetCore": "Warning"
                        }
                      }
                    }

                    """,
                [$"{Dir}/Properties/launchSettings.json"] = $$"""
                    {
                      "profiles": {
                        "{{Project}}": {
                          "commandName": "Project",
                          "launchBrowser": false,
                          "applicationUrl": "{{LaunchUrl}}",
                          "environmentVariables": {
                            "ASPNETCORE_ENVIRONMENT": "Development"
                          }
                        }
                      }
                    }

                    """,
                [$"{Dir}/Components/_Imports.razor"] = $"""
                    @using System.Globalization
                    @using Levee
                    @using Levee.Client
                    @using Levee.Web
                    @using Microsoft.AspNetCore.Components.Routing
                    @using Microsoft.AspNetCore.Components.Web
                    @using Microsoft.AspNetCore.Http
                    @using {Contracts}.Health
                    @using {Project}
                    @using {Project}.Components
                    @using {shared}
                    @using {shared}.Components

                    """,
                [$"{Dir}/Components/App.razor"] = """
                    <Shell><Routes /></Shell>

                    """,
                [$"{Dir}/Components/Shell.razor"] = $$"""
                    @* The web's document, every page's: the routed ones (App) and each page Levee's sign-in answers with. *@
                    <!DOCTYPE html>
                    <html lang="en">
                    <head>
                        <meta charset="utf-8" />
                        <meta name="viewport" content="width=device-width, initial-scale=1" />
                        <title>{{App.Name}}: {{Name}}</title>
                        @* The web's own address, its mount included: a relative link (./, settings) is beneath it wherever the web is deployed. *@
                        <base href="@($"{Http?.Request.PathBase}/")" />
                        @* No icon until the brand has one: the browser asks for no /favicon.ico, which nothing serves. *@
                        <link rel="icon" href="data:," />
                        <ThemeVariables Theme="Brand.Theme" />
                        <ViteAssets />
                    </head>
                    <body class="bg-background font-sans text-foreground">
                        <header class="flex items-center justify-between gap-4 border-b border-border p-4">
                            <a href="./" class="font-semibold">{{App.Name}}: {{Name}}</a>
                            @* A menu with no script: the browser opens it from its button and closes it on Escape or a click elsewhere; anchored places it against the button. *@
                            <button type="button" popovertarget="menu" style="anchor-name: --menu" class="rounded-control border border-input px-3 py-1">Menu</button>
                            <nav id="menu" popover style="position-anchor: --menu" class="anchored rounded-card bg-card p-2 text-card-foreground shadow-card">
                                <ul class="flex flex-col gap-1">
                                    <li><a href="./" class="block rounded-control px-3 py-1 hover:bg-accent hover:text-accent-foreground">Home</a></li>
                                </ul>
                            </nav>
                        </header>
                        @ChildContent
                        <PageWide />
                    </body>
                    </html>

                    @code {
                        [Parameter] public RenderFragment? ChildContent { get; set; }

                        [CascadingParameter] private HttpContext? Http { get; set; }

                        /// <summary>
                        /// A page of links alone (a sign-in that didn't finish, a consent refused): the browser's antiforgery cookie isn't
                        /// its to replace, so a form this layout grows (a sign-out button, a search) renders only where Plain is false.
                        /// </summary>
                        [Parameter] public bool Plain { get; set; }
                    }

                    """,
                [$"{Dir}/Components/Routes.razor"] = """
                    <Router AppAssembly="typeof(Entry).Assembly">
                        <Found Context="route"><RouteView RouteData="route" /></Found>
                    </Router>

                    """,
                [$"{Dir}/Components/Pages/Home.razor"] = $"""
                    @page "/"
                    <main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
                        <h1 class="text-2xl font-semibold">{App.Name}: {Name}</h1>
                        @* The page is sent at once; what waits on the platform asks for itself once it's shown. Not [StreamRendering], whose updates only Blazor's script applies (LEVEE025). *@
                        <HxRegion Get="@PingAnswer.For()" id="ping" class="rounded-card bg-card p-4 text-card-foreground">
                            <p class="text-muted-foreground">Asking the platform...</p>
                        </HxRegion>
                        <HelloForm />
                    </main>

                    """,
                [$"{Dir}/Components/PingAnswer.razor"] = $$"""
                    @attribute [Fragment("/ping")]
                    @inherits Fragment<Pong>
                    @inject LeveeClient Client

                    <p>The platform answered at {{Time("Data.At")}}.</p>

                    @code {
                        // Sent as the page's caller before the markup renders, so Data is loaded; its failure is the page's <levee-failure>.
                        protected override Task<Result<Pong>> LoadAsync(CancellationToken ct) => Client.SendAsync(new Ping(), ct);
                    }

                    """,
                [$"{Dir}/Components/SayHello.razor"] = $$"""
                    @attribute [Fragment("/hello", Method = FragmentMethod.Post)]
                    @inherits Fragment<Pong>
                    @inject LeveeClient Client

                    @if (Refused is not null)
                    {
                        <HelloForm Name="@Name" Refused="@Refused" />
                    }
                    else
                    {
                        <HelloForm Name="@Name" Answered="@Data" />
                    }

                    @code {
                        // A post's parameters are its form's fields, by name.
                        [Parameter] public string? Name { get; set; }

                        // Refused by the web or by the platform (a validation failure), the form comes back 422 with what's wrong by its
                        // field, swapped where it is; any other failure fails the render, as OrFail does.
                        protected override async Task<Result<Pong>> LoadAsync(CancellationToken ct)
                        {
                            if (string.IsNullOrWhiteSpace(Name))
                            {
                                return Refuse("name", "Write your name first.");
                            }
                            return await Client.SendAsync(new Ping(), ct);
                        }
                    }

                    """,
                [$"{Dir}/Components/HelloForm.razor"] = $$"""
                    <HxForm Post="@SayHello.For()" id="hello" class="flex flex-col gap-2 rounded-card bg-card p-4 text-card-foreground">
                        <label for="name" class="text-sm font-medium">Your name</label>
                        <{{Prefix}}-count class="flex flex-col gap-1">
                            <input id="name" name="name" value="@Name" maxlength="80" aria-invalid="@(Error is null ? "false" : "true")" aria-describedby="name-error"
                                   class="rounded-control border border-input bg-background p-2" />
                            <output class="text-xs text-muted-foreground"></output>
                        </{{Prefix}}-count>
                        @if (Error is not null)
                        {
                            <p id="name-error" class="text-sm text-destructive">@Error</p>
                        }
                        @if (Answered is not null)
                        {
                            <p data-focus tabindex="-1">Hello, @Name. The platform answered at {{Time("Answered.At")}}.</p>
                        }
                        <button type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">Say hello</button>
                    </HxForm>

                    @code {
                        [Parameter] public string? Name { get; set; }

                        [Parameter] public FormRefusal? Refused { get; set; }

                        [Parameter] public Pong? Answered { get; set; }

                        // The name's own error, or what the platform said of the whole when it named no field.
                        private string? Error => Refused is null ? null : Refused.For("name") ?? Refused.Message;
                    }

                    """,
                [$"{Dir}/ui/package.json"] = $$"""
                    {
                      "name": "{{Project.ToLowerInvariant().Replace('.', '-')}}",
                      "private": true,
                      "type": "module",
                      "dependencies": {
                    {{string.Join(",\n", UiPackages.Where(p => !p.Dev).Select(p => $"    \"{p.Name}\": \"{p.Version}\""))}}
                      },
                      "devDependencies": {
                    {{string.Join(",\n", UiPackages.Where(p => p.Dev).Select(p => $"    \"{p.Name}\": \"{p.Version}\""))}}
                      }
                    }

                    """,
                [$"{Dir}/ui/tsconfig.json"] = $$"""
                    {
                      "extends": "./.levee/tsconfig.base.json",
                      "include": ["src", "../../{{shared}}/ui/src"]
                    }

                    """,
                [$"{Dir}/ui/vite.config.ts"] = """
                    import tailwindcss from '@tailwindcss/vite';
                    import { defineConfig } from 'vite';
                    import levee from './.levee/vite.js';

                    export default defineConfig({ plugins: [levee(), tailwindcss()] });

                    """,
                [$"{Dir}/ui/src/main.ts"] = """
                    import 'levee';

                    """,
                [$"{Dir}/ui/src/main.css"] = """
                    @import "../.levee/theme.css";

                    """,
                [$"{Dir}/ui/src/elements/{Prefix}-count.ts"] = $$"""
                    import { LeveeElement } from 'levee';

                    /** How much its field holds, and may: <{{Prefix}}-count><input maxlength="80" /><output></output></{{Prefix}}-count>. */
                    export default class {{Class(Prefix + "-count")}} extends LeveeElement {
                      protected connected(): void {
                        const field = this.querySelector('input, textarea');
                        const output = this.querySelector('output');
                        if (!(field instanceof HTMLInputElement || field instanceof HTMLTextAreaElement) || output === null) return;
                        const show = (): void => {
                          output.textContent = field.maxLength > 0 ? `${field.value.length}/${field.maxLength}` : `${field.value.length}`;
                        };
                        show();
                        this.on(field, 'input', show);
                      }
                    }

                    """,
            };
            if (!Public)
            {
                foreach (var (path, page) in SignInPages())
                {
                    files[$"{Dir}/Components/{path}.razor"] = page;
                }
            }
            return files;
        }

        /// <summary>
        /// The pages Levee's sign-in answers with, the web's own in its own layout: what each says is the state Levee gives it,
        /// and each link that starts a sign-in or a sign-out is followed, never fetched ahead.
        /// </summary>
        private IEnumerable<(string Path, string Page)> SignInPages()
        {
            const string Main = "mx-auto flex max-w-md flex-col gap-4 p-4";
            const string Link = "underline";
            yield return ("SignOut", $$"""
                @inherits LeveePage<SignOutState>
                <Shell Plain="@(State.Continue is not null)">
                    <main class="{{Main}}">
                        <h1 class="text-2xl font-semibold">Sign out</h1>
                        @if (State.SignOut is { } signOut)
                        {
                            <p>Sign out of this browser: whoever is signed in here, and any sign-in still to finish, ends.</p>
                            <PostForm To="signOut"><button type="submit" class="rounded-control bg-primary px-3 py-1 text-primary-foreground">Sign out</button></PostForm>
                        }
                        else
                        {
                            <p><a href="@State.Continue" data-no-prefetch class="{{Link}}">Continue to sign out</a></p>
                        }
                    </main>
                </Shell>

                """);
            yield return ("SignInFailed", $$"""
                @inherits LeveePage<SignInFailedState>
                <Shell Plain="true">
                    <main class="{{Main}}">
                        <h1 class="text-2xl font-semibold">Sign-in didn't finish</h1>
                        @if (State.FinishSignIn is { } finish)
                        {
                            <p>What was made on this browser before signing in went to the person who signed in on it before you. Sign in as them to finish, or sign out of this browser to sign in as someone else.</p>
                            <p><a href="@finish" data-no-prefetch class="{{Link}}">Finish signing in</a></p>
                            <p><a href="@State.SignOut" data-no-prefetch class="{{Link}}">Sign out</a></p>
                        }
                        else
                        {
                            <p>@(State.Refused ? "The sign-in was refused or interrupted before it came back here." : "The sign-in couldn't be finished just now.")</p>
                            <p><a href="@State.TryAgain" data-no-prefetch class="{{Link}}">Try again</a></p>
                        }
                        <p class="text-sm text-muted-foreground">Trace id: <code>@State.TraceId</code></p>
                    </main>
                </Shell>

                """);
            yield return ("SessionUnavailable", $$"""
                @inherits LeveePage<SessionUnavailableState>
                <Shell Plain="true">
                    <main class="{{Main}}">
                        <h1 class="text-2xl font-semibold">Not available just now</h1>
                        @if (State.FinishSignIn is { } finish)
                        {
                            <p>The sign-in you started hasn't finished, and nothing of what you made is lost. Finish it, or sign out of this browser to start again.</p>
                            <p><a href="@finish" data-no-prefetch class="{{Link}}">Finish signing in</a></p>
                            <p><a href="@State.SignOut" data-no-prefetch class="{{Link}}">Sign out</a></p>
                        }
                        else
                        {
                            <p>Your session couldn't be checked just now, and nothing of it is lost. Try again in a moment.</p>
                            @if (State.TryAgain is { } again)
                            {
                                <p><a href="@again" data-no-prefetch class="{{Link}}">Try again</a></p>
                            }
                        }
                        <p class="text-sm text-muted-foreground">Trace id: <code>@State.TraceId</code></p>
                    </main>
                </Shell>

                """);
            if (!SignsIn)
            {
                yield return ("DevelopmentSignIn", $$"""
                    @inherits LeveePage<DevelopmentSignInState>
                    <Shell>
                        <main class="{{Main}}">
                            <h1 class="text-2xl font-semibold">Sign in</h1>
                            <p>Development only: whoever you say you are, with no password. The app's own sign-in takes this place everywhere else.</p>
                            @if (State.SignOut is { } signOut)
                            {
                                <PostForm To="signOut" class="flex items-center gap-2">
                                    <span>Signed in as @string.Join(", ", State.SignedInAs.Select(v => $"{v.Key} {v.Value}")).</span>
                                    <button type="submit" class="rounded-control border border-input px-3 py-1">Sign out</button>
                                </PostForm>
                            }
                            @if (State.Error is { } error)
                            {
                                <p role="alert" class="text-destructive">@error</p>
                            }
                            <PostForm To="State.SignIn" class="flex flex-col gap-2">
                                @foreach (var field in State.Fields)
                                {
                                    <label for="field-@field.Name">@field.Label</label>
                                    <input id="field-@field.Name" name="@field.Name" value="@field.Value" autofocus="@(field == State.Fields[0])" class="rounded-control border border-input px-3 py-1" />
                                }
                                <button type="submit" class="rounded-control bg-primary px-3 py-1 text-primary-foreground">Sign in</button>
                            </PostForm>
                        </main>
                    </Shell>

                    """);
            }
        }

        private string Program()
        {
            string[] usings =
            [
                "Levee.Client",
                "Levee.Generated",
                "Levee.Web",
                $"{Contracts}.Health",
                .. Public ? Array.Empty<string>() : [$"{App.Name}.{Shared}"],
                $"{Project}.Components",
            ];
            var client = Public
                ? """
                    // The platform, reached only through its typed client, over every Contracts project the web references. A public site
                    // sends as no one, so its writes carry no key and are sent once.
                    builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform, options => options.IdempotencyKeys = false);
                    """
                : SignsIn
                ? """
                    // The platform, reached only through its typed client, over every Contracts project the web references, each call as
                    // the page's caller: the token their sign-in holds goes with it.
                    builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardCredentials>();
                    builder.Services.AddTransient<ForwardCredentials>();
                    // Who the page's caller is: the Host's own sign-in (Levee.Identity), in Development too, where dev's Host answers over
                    // http (Identity:Authority, ClientId, ClientSecret), the session's tokens refreshed as it goes on and revoked as it signs out.
                    builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
                    builder.Services.AddAuthorization();
                    """
                : $$"""
                    // The platform, reached only through its typed client, over every Contracts project the web references, each call as
                    // the page's caller: the token their sign-in holds goes with it.
                    builder.Services.AddLeveeClient(LeveeWebCatalog.Catalog, http => http.BaseAddress = platform).AddHttpMessageHandler<ForwardCredentials>();
                    builder.Services.AddTransient<ForwardCredentials>();
                    // Who the page's caller is: Development's sign-in (no password), which refuses to start outside
                    // Development, its fields the claims the Host's Authentication.Principal reads, as the identity provider's token
                    // carries them: change both together. Everywhere else, the app's identity provider (Identity:Authority, ClientId,
                    // ClientSecret), the session's tokens refreshed as it goes on and revoked as it signs out.
                    var authentication = builder.Services.AddAuthentication();
                    if (builder.Environment.IsDevelopment())
                    {
                        authentication.AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject", "ada"){{(ReadsTenant ? ", new DevelopmentSignInField(\"tenant\", \"Tenant\", \"acme\")" : "")}});
                    }
                    else
                    {
                        authentication.AddLeveeSignIn(builder.Configuration);
                    }
                    builder.Services.AddAuthorization();
                    """;
            var signIn = Public ? "" : SignsIn ? """

                app.UseAuthentication();
                app.UseAuthorization();
                app.MapLeveeSignIn();
                """ : """

                app.UseAuthentication();
                app.UseAuthorization();
                if (app.Environment.IsDevelopment())
                {
                    app.MapLeveeDevelopmentSignIn();
                }
                else
                {
                    app.MapLeveeSignIn();
                }
                """;
            var web = Public
                ? "builder.Services.AddLeveeWeb();"
                : $$"""
                    // The pages its sign-in answers with, each the web's own component in its own layout. It answers at /sign-in,
                    // /sign-out, /sign-in/continue, /guest and /live/recheck unless o.Paths moves one (o.Paths.SignIn = "/login").
                    builder.Services.AddLeveeWeb(o =>
                    {
                        o.Pages.SignOut<SignOut>();
                        o.Pages.SignInFailed<SignInFailed>();
                        o.Pages.SessionUnavailable<SessionUnavailable>();{{(SignsIn ? "" : "\n    o.Pages.DevelopmentSignIn<DevelopmentSignIn>();")}}
                    });
                    """;
            return $$"""
                {{string.Concat(usings.Distinct().Select(u => $"using {u};\n"))}}
                var builder = WebApplication.CreateBuilder(args);
                {{web}}
                var platform = new Uri(builder.Configuration["{{Dev.PlatformSetting}}"]
                    ?? throw new InvalidOperationException("{{Dev.PlatformSetting}} isn't set: the URL of the Host that serves the app's catalog at /ops. Fix: set it to the Host's URL "
                        + "(\"Levee\": { \"Platform\": \"http://localhost:5100\" } in appsettings.Development.json, or the {{Dev.PlatformVariable}} environment variable); "
                        + "dotnet levee dev sets it where it runs one Host that listens, and says why where it runs several."));
                {{client}}

                var app = builder.Build();{{signIn}}

                // The pages, and each fragment (PingAnswer, SayHello) at its route: what htmx asks for, typed by the components that ask.
                app.MapLeveeWeb<App>();

                app.Run();

                """;
        }

        public static string Stub(string tests) => $$"""
            using System.Net;
            using System.Text;
            using System.Text.Json;
            using Levee;

            namespace {{tests}}.Webs;

            /// <summary>
            /// The platform on the wire, as a web's typed client reaches it: each operation answered as a test says, each call kept.
            /// It answers late, as a platform does: a stub that answered at once would pass a page that renders before its answer.
            /// </summary>
            public sealed class StubPlatform : HttpMessageHandler
            {
                private readonly Dictionary<string, (HttpStatusCode Status, string Json)> _answers = new(StringComparer.Ordinal);
                private readonly Dictionary<string, string> _streams = new(StringComparer.Ordinal);

                /// <summary>Each call's operation, as notes.list; a subscription's opening as notes.watch/events.</summary>
                public List<string> Sent { get; } = [];

                /// <summary>Each call's Authorization, as the web forwarded it: null for a call that carried none.</summary>
                public List<string?> Credentials { get; } = [];

                /// <summary>What each operation was last sent, as the web's client wrote its input.</summary>
                public Dictionary<string, string> Inputs { get; } = new(StringComparer.Ordinal);

                /// <summary>What <paramref name="operation"/> answers from now on, as the platform writes it.</summary>
                public void Answer(string operation, string json) => _answers[operation] = (HttpStatusCode.OK, json);

                /// <summary>What <paramref name="operation"/> is refused with from now on, as the platform writes its problem.</summary>
                public void Refuse(string operation, Error error)
                {
                    var problem = ProblemView.From(error, "trace-1");
                    _answers[operation] = ((HttpStatusCode)problem.Status, JsonSerializer.Serialize(problem, LeveeJson.Options));
                }

                /// <summary>
                /// What <paramref name="subscription"/> streams from now on, its server-sent events as the platform writes them
                /// (data: an item; event: following, its opening read's end), then ends.
                /// </summary>
                public void Stream(string subscription, string events) => _streams[$"{subscription}/events"] = events;

                protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    // Read from the path's end, so it's the operation wherever the platform serves them (o.Paths.Operations, the client's
                    // Prefix): a call's last segment, a subscription's opening (a GET of <operation>/events) its last two.
                    var path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    var operation = request.Method == HttpMethod.Get && path is [.., var subscription, "events"] ? $"{subscription}/events" : path[^1];
                    Sent.Add(operation);
                    Credentials.Add(request.Headers.Authorization?.ToString());
                    Inputs[operation] = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                    await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
                    if (_streams.TryGetValue(operation, out var events))
                    {
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(events, Encoding.UTF8, "text/event-stream") };
                    }
                    return _answers.TryGetValue(operation, out var answer)
                        ? new HttpResponseMessage(answer.Status)
                        {
                            Content = new StringContent(answer.Json, Encoding.UTF8, answer.Status == HttpStatusCode.OK ? "application/json" : "application/problem+json"),
                        }
                        : new HttpResponseMessage(HttpStatusCode.NotFound);
                }
            }

            """;

        public string Tests(string tests) => $$""""
            using System.Net;
            using Levee.Client;{{(SignsIn ? "\nusing Levee.Testing;" : "")}}
            using Microsoft.AspNetCore.Hosting;
            using Microsoft.AspNetCore.Mvc.Testing;
            using Microsoft.AspNetCore.TestHost;
            using Microsoft.Extensions.DependencyInjection;
            using {{tests}}.Webs;

            namespace {{tests}}.{{Name}};

            /// <summary>
            /// The {{Name}}'s pages as a browser gets them, through the web's own composition, against a platform stubbed on the wire;
            /// in Development, where a page links Vite's dev server and a test server starts none.
            /// </summary>
            public sealed class {{Name}}PagesTests : IAsyncDisposable
            {
                private const string Pong = """{"at":"2026-11-29T09:00:00+00:00"}""";

                private readonly StubPlatform _platform = new();
                private readonly WebApplicationFactory<{{Project}}.Entry> _web;

                public {{Name}}PagesTests() => _web = new WebApplicationFactory<{{Project}}.Entry>().WithWebHostBuilder(web =>
                {
                    web.UseEnvironment("Development");
                    web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");{{GenerateLive.IdentitySettings}}
                    web.ConfigureTestServices(services => services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => _platform));
                });

                public ValueTask DisposeAsync() => _web.DisposeAsync();

                private static CancellationToken Ct => TestContext.Current.CancellationToken;

                [Fact]
                public async Task The_home_page_links_vite_and_the_theme_and_asks_the_platform_once_its_loaded()
                {
                    var page = await _web.CreateClient().GetStringAsync("/", Ct);

                    Assert.Contains("<script type=\"module\" src=\"/_vite/src/main.ts\"></script>", page, StringComparison.Ordinal);
                    Assert.Contains("--theme-color-primary:", page, StringComparison.Ordinal);
                    Assert.Contains("hx-get=\"/ping\"", page, StringComparison.Ordinal);
                    Assert.Contains("<levee-toasts", page, StringComparison.Ordinal);
                    Assert.Empty(_platform.Sent);
                }

                [Fact]
                public async Task Ping_goes_through_the_typed_client_and_its_answer_is_a_fragment()
                {
                    _platform.Answer("health.ping", Pong);
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/ping");
                    request.Headers.Add("HX-Request", "true");

                    using var response = await _web.CreateClient().SendAsync(request, Ct);
                    var fragment = await response.Content.ReadAsStringAsync(Ct);

                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Contains("datetime=\"2026-11-29T09:00:00.0000000", fragment, StringComparison.Ordinal);
                    Assert.DoesNotContain("<html", fragment, StringComparison.Ordinal);
                    Assert.Equal("health.ping", Assert.Single(_platform.Sent));
                    Assert.Null(Assert.Single(_platform.Credentials));
                }

                [Fact]
                public async Task A_form_without_a_name_is_answered_422_as_the_form_again_and_one_with_a_name_is_sent()
                {
                    _platform.Answer("health.ping", Pong);
                    var client = _web.CreateClient();
                    var token = Token(await client.GetStringAsync("/", Ct));

                    using var refused = await client.SendAsync(Hello("", token), Ct);
                    var form = await refused.Content.ReadAsStringAsync(Ct);
                    using var sent = await client.SendAsync(Hello("Ada", token), Ct);

                    Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
                    Assert.StartsWith("<form id=\"hello\"", form.Trim(), StringComparison.Ordinal);
                    Assert.Contains("aria-invalid=\"true\"", form, StringComparison.Ordinal);
                    Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
                    Assert.Contains("Hello, Ada.", await sent.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
                    Assert.Equal("health.ping", Assert.Single(_platform.Sent));
                }{{SignInTest()}}

                /// <summary>The page's antiforgery token, which htmx sends as a header on every request that isn't a GET.</summary>
                private static string Token(string page)
                {
                    const string Meta = "name=\"levee-antiforgery\" content=\"";
                    var start = page.IndexOf(Meta, StringComparison.Ordinal) + Meta.Length;
                    return page[start..page.IndexOf('"', start)];
                }

                private static HttpRequestMessage Hello(string name, string token)
                {
                    var request = new HttpRequestMessage(HttpMethod.Post, "/hello") { Content = new FormUrlEncodedContent([new("name", name)]) };
                    request.Headers.Add("HX-Request", "true");
                    request.Headers.Add("RequestVerificationToken", token);
                    return request;
                }
            }

            """";

        /// <summary>The web in a browser: served on a port, against the platform stubbed on the wire, Chromium loading its home page.</summary>
        public string BrowserTests(string tests) => $$""""
            using System.Net;
            using Levee.Client;
            using Microsoft.AspNetCore.Hosting;
            using Microsoft.AspNetCore.Hosting.Server;
            using Microsoft.AspNetCore.Hosting.Server.Features;
            using Microsoft.AspNetCore.Mvc.Testing;
            using Microsoft.AspNetCore.TestHost;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Playwright;
            using {{tests}}.Webs;

            namespace {{tests}}.{{Name}};

            /// <summary>
            /// The {{Name}} in a browser: served on a port of its own, against a platform stubbed on the wire, in Development,
            /// where a page links Vite's dev server and none is started. Skipped where Chromium isn't installed, unless
            /// LEVEE_BROWSERS=required, as the app's CI sets it beside installing Chromium.
            /// </summary>
            public sealed class {{Name}}BrowserTests : IAsyncDisposable
            {
                private readonly StubPlatform _platform = new();
                private readonly WebApplicationFactory<{{Project}}.Entry> _web;

                public {{Name}}BrowserTests() => _web = new WebApplicationFactory<{{Project}}.Entry>().WithWebHostBuilder(web =>
                {
                    web.UseEnvironment("Development");
                    web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");{{GenerateLive.IdentitySettings}}
                    web.ConfigureTestServices(services => services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => _platform));
                });

                public ValueTask DisposeAsync() => _web.DisposeAsync();

                [Fact]
                public async Task The_home_page_opens_in_a_browser()
                {
                    _web.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
                    _web.StartServer();
                    using var playwright = await Playwright.CreateAsync();
                    await using var browser = await LaunchAsync(playwright);
                    var page = await browser.NewPageAsync();

                    await page.GotoAsync(_web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

                    Assert.Equal("{{App.Name}}: {{Name}}", await page.TitleAsync());
                }

                private static async Task<IBrowser> LaunchAsync(IPlaywright playwright)
                {
                    try
                    {
                        return await playwright.Chromium.LaunchAsync();
                    }
                    catch (PlaywrightException e) when (Environment.GetEnvironmentVariable("LEVEE_BROWSERS") != "required"
                        && e.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
                    {
                        Assert.Skip($"Chromium isn't installed here: pwsh {Path.Combine(AppContext.BaseDirectory, "playwright.ps1")} install chromium (--with-deps on Linux).");
                        throw;
                    }
                }
            }

            """";

        private string SignInTest() => Public ? "" : SignsIn ? """"


                [Fact]
                public async Task Signed_in_each_platform_call_carries_the_callers_token()
                {
                    _platform.Answer("health.ping", Pong);
                    using var ping = new HttpRequestMessage(HttpMethod.Get, "/ping");
                    ping.Headers.Add("HX-Request", "true");
                    // The cookie the web's sign-in sets once the provider signed the caller in, holding their access token.
                    ping.Headers.Add("Cookie", await LeveeWebSession.CookieAsync(_web.Services, "the-callers-token", ("sub", "ada"), ("levee_caller", "person")));

                    using var answered = await _web.CreateClient().SendAsync(ping, Ct);

                    Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
                    Assert.Equal("Bearer the-callers-token", Assert.Single(_platform.Credentials));
                }
            """" : $$""""


                [Fact]
                public async Task Signed_in_for_development_each_platform_call_carries_the_callers_token()
                {
                    _platform.Answer("health.ping", Pong);
                    var client = _web.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
                    var form = await client.GetStringAsync("/sign-in", Ct);

                    using var signedIn = await client.PostAsync("/sign-in", new FormUrlEncodedContent(
                        [new("sub", "ada"),{{(ReadsTenant ? " new(\"tenant\", \"acme\")," : "")}} new("returnUrl", "/"), new("__RequestVerificationToken", Field(form))]), Ct);
                    using var ping = new HttpRequestMessage(HttpMethod.Get, "/ping");
                    ping.Headers.Add("HX-Request", "true");
                    using var answered = await client.SendAsync(ping, Ct);

                    Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
                    Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
                    Assert.StartsWith("Bearer levee-dev.", Assert.Single(_platform.Credentials), StringComparison.Ordinal);
                }

                [Fact]
                public async Task Published_before_the_identity_provider_is_wired_a_caller_who_didnt_sign_in_is_sent_as_no_one()
                {
                    // As the web runs outside Development until the app's own sign-in is wired: authentication with no scheme at
                    // all, where asking for a saved token throws.
                    _platform.Answer("health.ping", Pong);
                    using var services = new ServiceCollection().AddAuthentication().Services.BuildServiceProvider();
                    var caller = new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services } };
                    using var forward = new global::{{App.Name}}.{{Shared}}.ForwardCredentials(caller) { InnerHandler = _platform };
                    using var client = new HttpClient(forward, disposeHandler: false);

                    using var answered = await client.PostAsync(new Uri("http://platform.test/ops/health.ping"), null, Ct);

                    Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
                    Assert.Null(Assert.Single(_platform.Credentials));
                }

                /// <summary>The sign-in form's antiforgery field, which a plain form posts.</summary>
                private static string Field(string form)
                {
                    const string Name = "name=\"__RequestVerificationToken\" value=\"";
                    var start = form.IndexOf(Name, StringComparison.Ordinal) + Name.Length;
                    return form[start..form.IndexOf('"', start)];
                }
            """";

    }

    // The claim read by name, however the call is spaced: FindFirstValue("tenant"), FindFirst( "tenant" ).
    [GeneratedRegex("""FindFirst(Value)?\(\s*"tenant"\s*\)""")]
    private static partial Regex TenantClaim();

    [GeneratedRegex("""^(?<indent>[ \t]*)<Project\s+Path="src/[^"]*"[^\n]*/>[ \t]*\n""", RegexOptions.Multiline)]
    private static partial Regex SourceProject();

    [GeneratedRegex("""^(?<indent>[ \t]*)<Project\s+Path="tests/[^"]*"[^\n]*/>[ \t]*\n""", RegexOptions.Multiline)]
    private static partial Regex TestProject();

}

/// <summary>
/// The app a web is written into: its solution, its Contracts project, and its webs' tests' project (its BrowserTest project,
/// or where one is made), from the directory it's run in.
/// </summary>
internal sealed partial record WebApp(string Root, string Name, string Solution, string Contracts, string Tests)
{
    /// <summary>Why the webs' tests can't be written into <see cref="Tests"/>: several BrowserTest projects, or another role at its path.</summary>
    public string? TestsUnclear { get; init; }

    /// <summary>The app a new web <paramref name="web"/> joins: refused for a name that isn't one or is taken.</summary>
    public static WebApp Find(string workingDirectory, string web)
    {
        if (!WebName().IsMatch(web))
        {
            throw new CliException($"'{web}' isn't a web's name. Fix: one PascalCase word for what it serves: Site, Admin, Portal.");
        }
        var app = Of(workingDirectory, $"or write the app with its web: dotnet levee new <Name> --web {web}");
        if (web == "Web")
        {
            throw new CliException($"src/{app.Name}.Web is the app's shared Web project, which its webs reference. Fix: name the web for what it serves: Site, Admin, Portal.");
        }
        if (Directory.Exists(Path.Combine(app.Root, "src", $"{app.Name}.{web}")))
        {
            throw new CliException($"src/{app.Name}.{web} is already there; nothing was written. Fix: name another web (dotnet levee generate web Admin), or move src/{app.Name}.{web} aside first.");
        }
        if (Files.SolutionProjects(app.Solution).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == $"{app.Name}.{web}") is { } project)
        {
            throw new CliException($"{app.Name}.{web} is already a project of the app ({Path.GetRelativePath(app.Root, project).Replace('\\', '/')}); nothing was written. "
                + "Fix: name the web for what it serves: Site, Admin, Portal.");
        }
        return app;
    }

    /// <summary>The app around <paramref name="workingDirectory"/>; <paramref name="otherwise"/> is its Fix's other way, when there's none.</summary>
    public static WebApp Of(string workingDirectory, string otherwise)
    {
        string? root = null;
        for (var dir = new DirectoryInfo(workingDirectory); dir is not null && root is null; dir = dir.Parent)
        {
            if (dir.EnumerateFiles("*.slnx").Any() || dir.EnumerateFiles("*.sln").Any())
            {
                root = dir.FullName;
            }
        }
        var contracts = root is null ? [] : Files.ProjectsOf(root, "Contracts");
        if (root is null || contracts.Count == 0)
        {
            throw new CliException($"{workingDirectory} isn't inside a Levee app: no solution listing a Contracts project (<LeveeRole>Contracts</LeveeRole>) at or above it. "
                + $"Fix: run it in the app's directory, {otherwise}.");
        }
        var solution = Files.Solution(root);
        var name = Path.GetFileNameWithoutExtension(solution);
        var contract = contracts.FirstOrDefault(c => Path.GetFileNameWithoutExtension(c) == $"{name}.Contracts") ?? (contracts.Count == 1 ? contracts[0] : null)
            ?? throw new CliException($"The app has {contracts.Count} Contracts projects and none is {name}.Contracts, so which catalog the web's client is typed by isn't clear. Fix: run it in an app whose catalog is {name}.Contracts.");
        var tests = Files.ProjectsOf(root, "BrowserTest");
        var conventional = Path.Combine(root, "tests", $"{name}.BrowserTests", $"{name}.BrowserTests.csproj");
        var browser = tests.FirstOrDefault(t => Path.GetFileNameWithoutExtension(t) == $"{name}.BrowserTests") ?? (tests.Count == 1 ? tests[0] : null);
        // Refused only where a web's tests are written (BrowserTests), so a command that reads the app for a hint isn't.
        var unclear = browser is not null ? null
            : tests.Count > 1
                ? $"The app has {tests.Count} BrowserTest projects ({string.Join(", ", tests.Select(t => Path.GetRelativePath(root, t)))}) and none is {name}.BrowserTests, "
                    + $"so which holds the webs' tests isn't clear; nothing was written. Fix: name the one that does {name}.BrowserTests."
            : File.Exists(conventional)
                ? $"{Path.GetRelativePath(root, conventional)} is there but isn't a BrowserTest project (<LeveeRole>BrowserTest</LeveeRole> in its own file), "
                    + "so the webs' tests aren't written into it; nothing was written. Fix: set its role there, or move it aside."
            : null;
        return new(root, name, solution, contract, browser ?? conventional) { TestsUnclear = unclear };
    }

    /// <summary>The app's webs: each project of the Web role whose ui/ has a Vite config, so never the shared Web project.</summary>
    public IReadOnlyList<string> Webs() =>
        [.. Files.ProjectsOf(Root, "Web").Where(p => File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "ui", "vite.config.ts")))];

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex WebName();
}
