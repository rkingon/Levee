using System.Diagnostics;
using System.Xml.Linq;

namespace Levee.Cli.Tests;

/// <summary>
/// What <c>new --web</c>, <c>generate web</c>, <c>generate live</c>, <c>generate action</c> and <c>generate form</c> write,
/// built as the app builds it, on Levee's packages packed from this build, under the scaffold's own warnings as errors: two
/// webs (one public) and the shared project, a live page in each over a subscription the app adds after them, a button on
/// one's rows sending a write held to the row's version (its ExpectedVersion a positional member, as a trial declared it), a
/// form on that page sending a write of what a reader types, LEVEE027 holding a shared element a web shows, and the webs'
/// page tests passing against a stubbed platform, a push, a stale version and a refused form among them. With Node.js and pnpm (or corepack), the webs' one install at the app's root as dev makes it, then a
/// web's Vite build as its publish makes it: the shared element a chunk of its own, the scripts typechecked, and a listener
/// misspelling what its event carries failing the build and the publish, and an image beside a shared component built into
/// the web's variants.
/// </summary>
public sealed class ScaffoldWebTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-web-scaffold-").FullName;

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal const int Timeout = 40 * 60_000;

    // Generous for a cold runner, which restores what the machine's cache lacks, and installs the webs' packages from the registry.
    internal static Steps Plan() => new(Timeout,
        ("pack", TimeSpan.FromMinutes(4)), ("build", TimeSpan.FromMinutes(10)), ("web tests", TimeSpan.FromMinutes(3)),
        ("pnpm install", TimeSpan.FromMinutes(3)), ("rebuild", TimeSpan.FromMinutes(2)), ("vite build", TimeSpan.FromMinutes(3)),
        ("mistyped build", TimeSpan.FromMinutes(2)), ("mistyped vite build", TimeSpan.FromMinutes(2)));

    private readonly Steps _steps = Plan();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task Edit(string path, string from, string to)
    {
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    private static async Task<int> Levee(string directory, params string[] args)
    {
        using var said = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, said, said, directory, ct: Ct);
        Assert.True(code == 0, said.ToString());
        return code;
    }

    [Fact(Timeout = Timeout)]
    public async Task Webs_written_by_new_and_generate_build_clean_and_their_pages_tests_pass()
    {
        var (packages, version) = await LeveePackages.PackedAsync(_steps.Next("pack"), Ct);

        await Levee(_dir, "new", "Acme.Billing", "--web", "Site", "--package-source", packages, "--no-build");
        var app = Path.Combine(_dir, "Acme.Billing");
        // A shared element's npm dependency goes in the shared project's own ui/package.json, a member of the workspace, which
        // makes it no web: its elements are still counted as shown by the webs beside it (LEVEE027).
        await File.WriteAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Web", "ui", "package.json"), """
            {
              "name": "acme-billing-web",
              "private": true,
              "type": "module"
            }
            """, Ct);
        await Levee(app, "generate", "web", "Admin", "--public");
        // An app whose Host has since taken sign-in's Host side: a web generated now signs in through it everywhere, its test
        // holding the session Levee.Testing makes. The reference is taken out again before the build: what a Host serving sign-in
        // writes beside it (its activation and mapping, the module composed where the context is) isn't what this builds.
        var hostProject = Path.Combine(app, "src", "Acme.Billing.Host", "Acme.Billing.Host.csproj");
        var hostAsWritten = await File.ReadAllTextAsync(hostProject, Ct);
        await Edit(hostProject, "<PackageReference Include=\"Levee.AspNetCore\" />",
            "<PackageReference Include=\"Levee.AspNetCore\" />\n    <PackageReference Include=\"Levee.Identity.Host\" />");
        await Levee(app, "generate", "web", "Portal");
        await File.WriteAllTextAsync(hostProject, hostAsWritten, Ct);
        // An image beside a shared component: its member compiles in the shared project, and each web's Vite builds it, with
        // the sharp the web lists.
        var marks = Directory.CreateDirectory(Path.Combine(app, "src", "Acme.Billing.Web", "Marks")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(marks, "logo-mark.png"), Convert.FromBase64String(LogoMark), Ct);
        await File.WriteAllTextAsync(Path.Combine(marks, "Logo.razor"), """
            @using Levee.Web
            <Picture Image="@Logo.Images.LogoMark" Alt="Acme" class="h-8 w-auto" />
            """, Ct);
        await Edit(Path.Combine(app, "src", "Acme.Billing.Admin", "ui", "package.json"), "\"devDependencies\": {", "\"devDependencies\": {\n    \"sharp\": \"0.35.6\",");
        Assert.Contains("  - src/Acme.Billing.Web/ui\n", await File.ReadAllTextAsync(Path.Combine(app, "pnpm-workspace.yaml"), Ct), StringComparison.Ordinal);
        // A live page over a subscription the app adds after its webs, as generate operation writes it, with the list it loads:
        // one scoped by its route's tenant, its items' members shown; one that takes nothing, its item only an instant.
        Directory.CreateDirectory(Path.Combine(app, "src", "Acme.Billing.Contracts", "Notes"));
        await File.WriteAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Contracts", "Notes", "NoteView.cs"), """
            namespace Acme.Billing.Contracts.Notes;

            public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt, IReadOnlyList<string> Tags, uint Version);

            public enum NoteState { Open, Done }
            """, Ct);
        await Levee(app, "generate", "operation", "notes.watch", "WatchNotes", "--subscription", "--result", "NoteView", "--scoped-by", "Tenant", "--access", "member", "--summary", "A tenant's notes as they change.");
        await Levee(app, "generate", "operation", "notes.list", "ListNotes", "--result", "IReadOnlyList<NoteView>", "--scoped-by", "Tenant", "--access", "member", "--summary", "A tenant's notes.");
        await Levee(app, "generate", "live", "Notes", "--from", "WatchNotes", "--web", "Site");
        // A button on each of its rows, sending a write held to the version the row showed: the operation generate operation
        // writes, given the row's id and the version its caller saw as the trial declared it, ExpectedVersion itself.
        await Levee(app, "generate", "operation", "notes.archive", "ArchiveNote", "--writes", "--idempotency", "idempotent", "--scoped-by", "Tenant", "--access", "member", "--summary", "Archives a note.");
        await Edit(Path.Combine(app, "src", "Acme.Billing.Contracts", "Notes", "ArchiveNote.cs"), "ArchiveNote(string Tenant) : IOperation<Unit>, IScopedOperation\n{\n", """
            ArchiveNote(string Tenant, Guid Id, uint ExpectedVersion) : IOperation<Unit>, IScopedOperation, IVersionedOperation<Guid>
            {
                Guid IVersionedOperation<Guid>.RootId => Id;

            """);
        // Its generated test sends what its contract declares, as an app widening a contract widens its tests.
        await Edit(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "Notes", "ArchiveNoteTests.cs"), "new ArchiveNote(Unwritten<string>(\"the Tenant it's sent in\"))",
            "new ArchiveNote(Unwritten<string>(\"the Tenant it's sent in\"), Guid.CreateVersion7(), 0)");
        await Levee(app, "generate", "action", "Archive", "--on", "Notes", "--operation", "ArchiveNote", "--web", "Site", "--confirm", "Archive this note?");
        // A form on the same page, sending a write generate operation writes, given what a reader types: text, a number, a
        // choice, a date they may leave empty, a checkbox, and the form's own id.
        await Levee(app, "generate", "operation", "notes.create", "CreateNote", "--writes", "--idempotency", "conflicts", "--scoped-by", "Tenant", "--result", "NoteView", "--access", "member", "--summary", "Writes a note.");
        await Edit(Path.Combine(app, "src", "Acme.Billing.Contracts", "Notes", "CreateNote.cs"), "CreateNote(string Tenant) : IOperation<NoteView>, IScopedOperation\n",
            "CreateNote(Guid Id, string Tenant, string Text, int Priority, NoteState State, DateOnly? Due, bool Pinned) : IOperation<NoteView>, IScopedOperation\n");
        await Edit(Path.Combine(app, "tests", "Acme.Billing.PipelineTests", "Notes", "CreateNoteTests.cs"), "new CreateNote(Unwritten<string>(\"the Tenant it's sent in\"))",
            "new CreateNote(Guid.CreateVersion7(), Unwritten<string>(\"the Tenant it's sent in\"), \"Hello\", 1, NoteState.Open, null, false)");
        await Levee(app, "generate", "form", "NewNote", "--operation", "CreateNote", "--on", "Notes", "--web", "Site");
        // The same on the web that signs in through the Host, the operation named as the catalog spells it: their tests start the
        // web with its identity provider's settings, which it reads as it starts.
        await Levee(app, "generate", "live", "Notes", "--from", "WatchNotes", "--web", "Portal");
        await Levee(app, "generate", "form", "NewNote", "--operation", "notes.create", "--on", "Notes", "--web", "Portal");
        await Levee(app, "generate", "operation", "health.ticks", "WatchTicks", "--subscription", "--result", "Pong", "--unscoped", "--access", "anyone", "--summary", "The platform's time as it passes.");
        await Levee(app, "generate", "operation", "health.recent", "RecentTicks", "--result", "IReadOnlyList<Pong>", "--unscoped", "--access", "anyone", "--summary", "The platform's last times.");
        await Levee(app, "generate", "live", "Ticks", "--from", "WatchTicks", "--web", "Admin");

        var scaffolded = global::Levee.Cli.Cli.Version;
        await Edit(Path.Combine(app, "Directory.Packages.props"), $"Version=\"{scaffolded}\"", $"Version=\"{version}\"");
        var machine = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await Edit(Path.Combine(app, "nuget.config"), "<packageSources>", $"""
            <fallbackPackageFolders><add key="machine" value="{machine}" /></fallbackPackageFolders>
              <packageSources>
            """);

        var build = await Processes.DotnetAsync(app, ["build", "Acme.Billing.slnx", "-c", Configuration, "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("build"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") });
        Assert.True(build.Code == 0, build.Output);
        // Its build lists the shared project for levee() and Tailwind, and hands the shared project the webs' markup for LEVEE027.
        Assert.Contains("Acme.Billing.Web", await File.ReadAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Site", "ui", ".levee", "shared.json"), Ct), StringComparison.Ordinal);
        Assert.Contains("<acme-time>", await File.ReadAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Web", "obj", Configuration, "net10.0", "levee-webs.markup"), Ct), StringComparison.Ordinal);
        // And declares every element a web shows, its own and the shared project's, with no declaration in an element's file.
        var elements = await File.ReadAllTextAsync(Path.Combine(app, "src", "Acme.Billing.Admin", "ui", ".levee", "elements.d.ts"), Ct);
        Assert.Contains("    'acme-count': InstanceType<typeof import('../src/elements/acme-count').default>;\n", elements, StringComparison.Ordinal);
        Assert.Contains("    'acme-time': InstanceType<typeof import('../../../Acme.Billing.Web/ui/src/elements/acme-time').default>;\n", elements, StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.GetFiles(app, "*.ts", SearchOption.AllDirectories).Where(f => f.Contains(Path.Combine("ui", "src", "elements", ""), StringComparison.Ordinal)),
            f => File.ReadAllText(f).Contains("HTMLElementTagNameMap", StringComparison.Ordinal));

        var results = Path.Combine(_dir, "results.xml");
        var tests = await Processes.DotnetAsync(app, [Path.Combine(app, "tests", "Acme.Billing.BrowserTests", "bin", Configuration, "net10.0", "Acme.Billing.BrowserTests.dll"),
            "-class", "Acme.Billing.BrowserTests.Site.SitePagesTests", "-class", "Acme.Billing.BrowserTests.Admin.AdminPagesTests",
            "-class", "Acme.Billing.BrowserTests.Site.NotesPageTests", "-class", "Acme.Billing.BrowserTests.Admin.TicksPageTests", "-class", "Acme.Billing.BrowserTests.Site.ArchiveActionTests",
            "-class", "Acme.Billing.BrowserTests.Site.NewNoteFormTests", "-class", "Acme.Billing.BrowserTests.Portal.PortalPagesTests",
            "-class", "Acme.Billing.BrowserTests.Portal.NotesPageTests", "-class", "Acme.Billing.BrowserTests.Portal.NewNoteFormTests", "-xml", results], _steps.Next("web tests"), Ct);
        Assert.True(tests.Code == 0, tests.Output);
        var ran = XDocument.Load(results).Descendants("test").ToList();
        // The form's: a send, a refusal, and its five fields' keys and one as a path; and the anonymous call published. Each
        // live page's three: its first paint, a change, and a write between its render and its stream's opening. The Portal's
        // four, its signed-in call carrying the session's token, and its own live page and form, as the Site's.
        Assert.Equal(30 + 3 + 8, ran.Count);
        Assert.Contains(ran, t => ((string?)t.Attribute("name"))!.EndsWith("Signed_in_each_platform_call_carries_the_callers_token", StringComparison.Ordinal)
            && ((string?)t.Attribute("type"))!.EndsWith("PortalPagesTests", StringComparison.Ordinal));
        Assert.All(ran, t => Assert.Equal("Pass", (string?)t.Attribute("result")));

        if (Node() is { } why)
        {
            Assert.Skip($"The rest builds a web's Vite project, which needs Node.js and pnpm: {why}.");
        }
        var admin = Path.Combine(app, "src", "Acme.Billing.Admin");
        // Both webs, one install at the root, as dev runs it.
        var (root, command) = Assert.Single(Dev.Installs(Dev.Find(app), Web.Vite.PackageManager.Runs));
        Assert.Equal(app, root);
        var install = await Processes.RunAsync(Command(command, root), _steps.Next("pnpm install"), Ct);
        Assert.True(install.Code == 0, install.Output);
        Assert.True(File.Exists(Path.Combine(app, "pnpm-lock.yaml")));
        Assert.False(File.Exists(Path.Combine(admin, "ui", "pnpm-lock.yaml")));
        Assert.Contains("didn't run: its packages aren't installed", build.Output, StringComparison.Ordinal);
        // A shared element queried by its tag is its class, which only the build's declaration says.
        var element = Directory.GetFiles(Path.Combine(admin, "ui", "src", "elements"), "*-count.ts").Single();
        await Edit(element, "this.on(field, 'input', show);", "this.on(field, 'input', show);\n    const time: LeveeElement | null = document.querySelector('acme-time');\n    output.hidden = time === null;");
        // Installed, the web's build holds its scripts and the shared project's to the rules.
        var rebuilt = await Processes.DotnetAsync(admin, ["build", "-c", Configuration, "--no-restore", "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("rebuild"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") });
        Assert.True(rebuilt.Code == 0, rebuilt.Output);
        Assert.DoesNotContain("LeveeWebScripts", rebuilt.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(admin, "obj", Configuration, "net10.0", "levee-web-scripts.checked")), rebuilt.Output);
        // Its scripts and the shared project's typechecked by the same build, against the events it wrote.
        Assert.True(File.Exists(Path.Combine(admin, "obj", Configuration, "net10.0", "levee-web-types.checked")), rebuilt.Output);
        var vite = await Processes.DotnetAsync(admin, ["msbuild", "-t:LeveeWebBuildUi", $"-p:Configuration={Configuration}", "-nologo", "-v:m", "-nodeReuse:false"], _steps.Next("vite build"), Ct);
        Assert.True(vite.Code == 0, vite.Output);
        var manifest = await File.ReadAllTextAsync(Path.Combine(admin, "wwwroot", "dist", ".vite", "manifest.json"), Ct);
        Assert.Contains("Acme.Billing.Web/ui/src/elements/acme-time.ts", manifest, StringComparison.Ordinal);
        var images = await File.ReadAllTextAsync(Path.Combine(admin, "wwwroot", "dist", ".vite", "images.json"), Ct);
        Assert.Contains("\"Acme.Billing.Web/Marks/logo-mark.png\"", images, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"image/avif\"", images, StringComparison.Ordinal);

        // An event the web raises, and an element's listener misspelling what it carries: the trial's toast showed "undefined".
        await File.WriteAllTextAsync(Path.Combine(admin, "AdminEvents.cs"), """
            using Levee.Web;

            namespace Acme.Billing.Admin;

            public static class AdminEvents
            {
                public static readonly HxEvent<Saved> Saved = new("admin-saved");
            }

            public sealed record Saved(string Title);
            """, Ct);
        await Edit(element, "this.on(field, 'input', show);", "this.on(field, 'input', show);\n    this.on(document, 'admin-saved', (event) => { output.textContent = event.detail.titel; });");
        // And a tag misspelled where it's asked for by its type.
        await Edit(element, "document.querySelector('acme-time')", "document.querySelector<'acme-tme'>('acme-tme')");
        var mistyped = await Processes.DotnetAsync(admin, ["build", "-c", Configuration, "--no-restore", "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], _steps.Next("mistyped build"), Ct,
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = Path.Combine(_dir, "restored") });
        Assert.NotEqual(0, mistyped.Code);
        Assert.Matches(@"-count\.ts\(\d+,\d+\): error TS2551: Property 'titel' does not exist on type '\{ readonly title: string; \}'\. Did you mean 'title'\?", mistyped.Output);
        Assert.Matches(@"-count\.ts\(\d+,\d+\): error TS2344: ", mistyped.Output);
        var unshipped = await Processes.DotnetAsync(admin, ["msbuild", "-t:LeveeWebBuildUi", $"-p:Configuration={Configuration}", "-nologo", "-v:m", "-nodeReuse:false"], _steps.Next("mistyped vite build"), Ct);
        Assert.NotEqual(0, unshipped.Code);
        Assert.Contains("error TS2551: Property 'titel' does not exist", unshipped.Output, StringComparison.Ordinal);
        Assert.Contains("This web's TypeScript has the errors above, so its Vite build didn't run.", unshipped.Output, StringComparison.Ordinal);
    }

    /// <summary>A 64 by 32 PNG.</summary>
    private const string LogoMark =
        "iVBORw0KGgoAAAANSUhEUgAAAEAAAAAgCAIAAAAt/+nTAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAAYElEQVRYhe2SQQkAQRDDqiWeanJVnoh7hIFCBKSh4fU00Q3YgOoV2YV6l+gGbED1iuxCvUt0AzagekV2od4lugEbUL0iu1DvEt2ADahekV2od4luwAZUr8gu1LtEN/jJB2J7CIjK4qrLAAAAAElFTkSuQmCC";

    private static ProcessStartInfo Command(IReadOnlyList<string> command, string directory)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", ["/c", .. command]) : new ProcessStartInfo(command[0], command.Skip(1));
        start.WorkingDirectory = directory;
        start.Environment["COREPACK_ENABLE_DOWNLOAD_PROMPT"] = "0";
        return start;
    }

    /// <summary>Why a web's Vite can't be installed and run here, or null when it can.</summary>
    private static string? Node()
    {
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var version = node.StandardOutput.ReadToEnd();
            node.WaitForExit();
            return Dev.NodeProblem(version) is not null ? $"Node.js {version.Trim()} is older than Vite runs on"
                : Web.Vite.PackageManager.Runs("pnpm") || Web.Vite.PackageManager.Runs("corepack") ? null
                : "neither pnpm nor corepack, which provides it, is on the PATH";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "Node.js isn't on the PATH";
        }
    }
}
