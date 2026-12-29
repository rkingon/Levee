using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate emails</c>: the app's emails as Mailboat's Razor components, in a project of their own the Adapter
/// project renders from, each held to the files it was accepted as by a unit test. The app references Mailboat and owns every
/// file from then on; no package of Levee's does. <c>new --emails</c> writes them through this.
/// </summary>
[Brief("An email people read (an invitation, a receipt, a sign-in code)",
    Shape = "`dotnet levee generate emails` (or `new --emails`) writes `src/<App>.Emails`, a Razor project of Mailboat templates (`EmailTemplate<TTemplate, TModel>`, its `Subject` and its `Samples()`), and a unit test holding each sample to its accepted snapshot. The port takes what the email says, never markup; its vendor's adapter renders it with `IEmailRenderer`. Seen with `dotnet mailboat dev`.",
    Doc = "docs/providers.md#An email's templates")]
internal static partial class GenerateEmails
{
    public const string Command = "generate emails";

    /// <summary>The Mailboat the snapshots under Generate/Emails were accepted at: move it and they're accepted again.</summary>
    internal const string MailboatVersion = "0.1.0";

    internal const string Tool = "mailboat.cli";

    /// <summary>The app the snapshots were accepted in, whose name is each app's own in what's written.</summary>
    private const string AcceptedIn = "Acme.Billing";

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var root = Files.AppRoot(workingDirectory);
        var name = Path.GetFileNameWithoutExtension(Files.Solution(root));
        var adapters = GenerateAdapter.Destination(root, workingDirectory, "Adapter", args.Option("project") ?? Conventional(root, "Adapter", $"{name}.Adapters"),
            "--project", "the Adapter project that renders them");
        var tests = GenerateAdapter.Destination(root, workingDirectory, "UnitTest", args.Option("tests") ?? Conventional(root, "UnitTest", $"{name}.UnitTests"),
            "--tests", "the UnitTest project their test is written in");
        var xunit = await GenerateAdapter.XunitAsync(tests, "UnitTest", ct);

        var starter = Write(root, adapters, tests, xunit, output);

        var roots = Files.ProjectsOf(root, "Composition") is { Count: > 0 } compositions ? compositions : Files.ProjectsOf(root, "Host");
        var unreferenced = roots.Any(r => GenerateAdapter.References(File.ReadAllText(r), adapters)) ? ""
            : $"\n  Reference {Path.GetFileName(adapters)} from the project that composes the app: IEmailRenderer is registered wherever it's referenced.";
        output.WriteLine($"""

            {name}'s emails are written, {starter} the first. Next:
              dotnet tool restore
              dotnet mailboat dev --project src/{name}.Emails   # each email as it's written, light and dark
              dotnet test {Relative(root, Path.GetDirectoryName(tests)!)}   # each held to its snapshot; MAILBOAT_ACCEPT=1 accepts a change
            A mail vendor's adapter renders one through IEmailRenderer: RenderAsync({starter}.For(new(...)), cancellationToken: ct) answers its Subject, Html and Text.{unreferenced}
            """);
        return 0;
    }

    /// <summary>The project of the name a scaffolded app gives it, where several have the role.</summary>
    private static string? Conventional(string root, string role, string name) =>
        Files.ProjectsOf(root, role).Where(p => Path.GetFileNameWithoutExtension(p) == name).ToList() is [var one] ? one : null;

    /// <summary>Writes the emails into the app <c>new</c> staged, whose projects are its own.</summary>
    internal static void Write(string root, string name) =>
        Write(root, Path.Combine(root, "src", $"{name}.Adapters", $"{name}.Adapters.csproj"), Path.Combine(root, "tests", $"{name}.UnitTests", $"{name}.UnitTests.csproj"),
            xunit: true, TextWriter.Null);

    /// <summary>Every file at once, or none: whatever is already where one goes refuses it all. Answers the first email's name.</summary>
    private static string Write(string root, string adapters, string tests, bool xunit, TextWriter output)
    {
        var solution = Files.Solution(root);
        var name = Path.GetFileNameWithoutExtension(solution);
        if (!NewApp.IsAppName(name))
        {
            throw new CliException($"{Path.GetFileName(solution)} doesn't name a namespace, and the emails are {name}.Emails; nothing was written. Fix: name the solution for the app, PascalCase and dotted (Acme.Billing.slnx).");
        }
        if (!solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException($"{Path.GetFileName(solution)} is a .sln, and the emails are added to the app's .slnx; nothing was written. "
                + $"Fix: dotnet sln {Path.GetFileName(solution)} migrate, which writes its .slnx, then remove the .sln.");
        }
        var project = Path.Combine(root, "src", $"{name}.Emails", $"{name}.Emails.csproj");
        if (Files.SolutionEntries(solution).Any(e => Path.GetFileNameWithoutExtension(e.Path) == $"{name}.Emails"))
        {
            throw new CliException($"{Path.GetFileName(solution)} already lists {name}.Emails; nothing was written. Fix: add an email there, as its own are written, or take it out of the solution first.");
        }
        var signIn = Files.ProjectsOf(root, "Host").Any(GenerateWeb.ServesSignIn);
        var starter = signIn ? "SignInCode" : "Welcome";

        var plan = new GenerateAdapter.Plan(root);
        Dictionary<string, string> files = new()
        {
            [project] = Project(project, adapters, root),
            [Path.Combine(Path.GetDirectoryName(adapters)!, "EmailRendering.cs")] = Setup(name, Files.RootNamespace(adapters)),
            [Path.Combine(Path.GetDirectoryName(tests)!, "Emails", "EmailTests.cs")] = Test(name, Files.RootNamespace(tests), starter, xunit),
        };
        foreach (var (file, content) in Templates(name, signIn))
        {
            files[Path.Combine(Path.GetDirectoryName(project)!, file)] = content;
        }
        foreach (var (file, content) in Snapshots(name, starter))
        {
            files[Path.Combine(Path.GetDirectoryName(tests)!, "Emails", "__emails__", $"{name}.Emails.{starter}", file)] = content;
        }
        // The project's directory first: anything in it would be the project's.
        if (files.Keys.Prepend(Path.GetDirectoryName(project)!).FirstOrDefault(Taken) is { } there)
        {
            throw new CliException($"{plan.Display(there)} is already there, or a file is where its directory goes; nothing was written. Fix: move it aside.");
        }
        foreach (var (path, content) in files)
        {
            plan.Create(path, content);
        }

        plan.Edit(solution, text => GenerateWeb.AddToSolution(text, [plan.Display(project)]));
        Refer(plan, adapters, project);
        Refer(plan, tests, project);
        var testsCentral = GenerateAdapter.Central(tests, root);
        if (!Pinned(File.ReadAllText(tests), "PackageReference", "Mailboat.Testing", plan.Display(tests)))
        {
            plan.Edit(tests, text => GenerateAdapter.AddItem(text, "PackageReference", testsCentral is null
                ? $"""<PackageReference Include="Mailboat.Testing" Version="{MailboatVersion}" />"""
                : """<PackageReference Include="Mailboat.Testing" />"""));
        }
        Pin(plan, GenerateAdapter.Central(project, root), "Mailboat");
        Pin(plan, testsCentral, "Mailboat.Testing");
        PinTool(plan, root);

        plan.Write();
        foreach (var change in plan.Changes)
        {
            output.WriteLine($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        return starter;
    }

    private static bool Taken(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            return true;
        }
        var dir = Path.GetDirectoryName(path);
        while (dir is not null && !Directory.Exists(dir))
        {
            if (File.Exists(dir))
            {
                return true;
            }
            dir = Path.GetDirectoryName(dir);
        }
        return false;
    }

    private static void Refer(GenerateAdapter.Plan plan, string from, string project) =>
        plan.Edit(from, text => GenerateAdapter.AddItem(text, "ProjectReference", $"""<ProjectReference Include="{Relative(Path.GetDirectoryName(from)!, project)}" />"""));

    private static void Pin(GenerateAdapter.Plan plan, string? central, string package)
    {
        if (central is null)
        {
            return;
        }
        plan.Edit(central, text => Pinned(text, "PackageVersion", package, plan.Display(central)) ? text
            : GenerateAdapter.AddItem(text, "PackageVersion", $"""<PackageVersion Include="{package}" Version="{MailboatVersion}" />"""));
    }

    /// <summary>Whether <paramref name="package"/> is there, refused at another version than the snapshots were accepted at.</summary>
    private static bool Pinned(string text, string kind, string package, string file)
    {
        if (Item().Matches(text).FirstOrDefault(m => m.Groups["kind"].Value == kind && string.Equals(m.Groups["package"].Value, package, StringComparison.OrdinalIgnoreCase)) is not { } item)
        {
            return false;
        }
        if (item.Groups["version"] is { Success: true, Value: var version } && version != MailboatVersion)
        {
            throw Other(file, package, version);
        }
        return true;
    }

    private static CliException Other(string file, string package, string version) =>
        new($"{file} has {package} at {version}, and the emails this writes were accepted at Mailboat {MailboatVersion}; nothing was written. "
            + $"Fix: move it to {MailboatVersion}, run this, then move it back and accept them again (MAILBOAT_ACCEPT=1 dotnet test).");

    private static void PinTool(GenerateAdapter.Plan plan, string root)
    {
        var tool = $$"""
            {
              "version": 1,
              "isRoot": true,
              "tools": {
                "{{Tool}}": {
                  "version": "{{MailboatVersion}}",
                  "commands": ["dotnet-mailboat"],
                  "rollForward": false
                }
              }
            }

            """;
        string[] places = [Path.Combine(root, ".config", "dotnet-tools.json"), Path.Combine(root, "dotnet-tools.json")];
        if (places.FirstOrDefault(File.Exists) is not { } manifest)
        {
            plan.Create(places[0], tool);
            return;
        }
        if (NewApp.Tools(File.ReadAllText(manifest)) is not { } tools)
        {
            throw new CliException($"{plan.Display(manifest)} isn't a tool manifest; nothing was written. Fix: correct it, or move it aside.");
        }
        if (tools.FirstOrDefault(t => string.Equals(t.Key, Tool, StringComparison.OrdinalIgnoreCase)).Value is JsonObject there && (string?)there["version"] is { } version && version != MailboatVersion)
        {
            throw Other(plan.Display(manifest), Tool, version);
        }
        plan.Edit(manifest, text => NewApp.WithTools(text, tool));
    }

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>What an app gives each project in its Directory.Build.props the project leaves to it; what it doesn't, the project says itself.</summary>
    private static string Project(string project, string adapters, string root)
    {
        var shared = BuildProps(project);
        var central = GenerateAdapter.Central(project, root) is not null;
        var properties = string.Concat(new[] { ("TargetFramework", "net10.0"), ("Nullable", "enable"), ("ImplicitUsings", "enable") }
            .Where(p => !shared.Contains($"<{p.Item1}>", StringComparison.Ordinal)).Select(p => $"    <{p.Item1}>{p.Item2}</{p.Item1}>\n"));
        // Mailboat names a template, and so its snapshot, by the namespace.
        properties += shared.Contains("<RootNamespace>", StringComparison.Ordinal) ? $"    <RootNamespace>{Path.GetFileNameWithoutExtension(project)}</RootNamespace>\n" : "";
        var levee = shared.Contains("Include=\"Levee\"", StringComparison.Ordinal) ? ""
            : $"    <PackageReference Include=\"Levee\"{(central ? "" : $" Version=\"{GenerateAdapter.LeveeVersion(File.ReadAllText(adapters))}\"")} />\n";
        return $"""
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <PropertyGroup>
            {properties}    <LeveeRole>Infrastructure</LeveeRole>
              </PropertyGroup>
              <ItemGroup>
            {levee}    <PackageReference Include="Mailboat"{(central ? "" : $" Version=\"{MailboatVersion}\"")} />
              </ItemGroup>
            </Project>

            """;
    }

    // MSBuild reads the nearest, and one above it only where that one imports it.
    private static string BuildProps(string project)
    {
        var read = "";
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!); dir is not null; dir = dir.Parent)
        {
            if (Path.Combine(dir.FullName, "Directory.Build.props") is var props && File.Exists(props))
            {
                var text = File.ReadAllText(props);
                read += text;
                if (!text.Contains("<Import", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        return read;
    }

    private static string Setup(string name, string ns) => $$"""
        using Levee;
        using Mailboat;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;

        namespace {{ns}};

        /// <summary>IEmailRenderer, which a mail vendor's adapter renders {{name}}.Emails' templates with.</summary>
        internal static class EmailRendering
        {
            [AdapterSetup]
            internal static void AddEmailRendering(IServiceCollection services, IConfiguration? configuration) => services.AddMailboat();
        }

        """;

    private static string Test(string name, string ns, string starter, bool xunit) => $$"""
        using {{name}}.Emails;
        using Mailboat.Testing;{{(xunit ? "" : "\nusing Xunit;")}}

        namespace {{ns}}.Emails;

        /// <summary>Every email's samples, held to the files they were accepted as: MAILBOAT_ACCEPT=1 dotnet test accepts a change.</summary>
        public sealed class EmailTests
        {
            public static TheoryData<SampleEmail> Samples => [.. EmailSamples.In(typeof({{starter}}Model).Assembly)];

            [Theory, MemberData(nameof(Samples))]
            public Task An_email_is_as_it_was_accepted(SampleEmail email) =>
                EmailSnapshot.VerifyAsync(email, cancellationToken: TestContext.Current.CancellationToken);
        }

        """;

    private static IEnumerable<(string File, string Content)> Snapshots(string name, string starter)
    {
        var assembly = typeof(GenerateEmails).Assembly;
        var prefix = $"Levee.Cli.emails/{starter}/";
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            yield return (resource[prefix.Length..], reader.ReadToEnd().ReplaceLineEndings("\n").Replace(AcceptedIn, name, StringComparison.Ordinal));
        }
    }

    private static Dictionary<string, string> Templates(string name, bool signIn)
    {
        Dictionary<string, string> files = new()
        {
            ["_Imports.razor"] = $"@using {name}.Emails.Shared\n@using Mailboat\n",
            ["Shared/Layout.razor"] = $$"""
                <EmailDocument Preview="@Preview" class="page">
                    <Container>
                        <Section class="mark">{{name}}</Section>
                        <Section class="card">@ChildContent</Section>
                    </Container>
                </EmailDocument>

                @code {
                    [Parameter, EditorRequired] public string Preview { get; set; } = "";

                    [Parameter, EditorRequired] public RenderFragment? ChildContent { get; set; }
                }

                """,
            ["emails.css"] = """
                :root {
                    --page: #f3f4f6;
                    --card: #ffffff;
                    --ink: #111827;
                    --muted: #4b5563;
                    --brand: #1d4ed8;
                    --on-brand: #ffffff;
                }

                @media (prefers-color-scheme: dark) {
                    :root {
                        --page: #111827;
                        --card: #1f2937;
                        --ink: #f9fafb;
                        --muted: #d1d5db;
                    }
                }

                .page {
                    padding: 32px 16px;
                    background-color: var(--page);
                    color: var(--ink);
                    font-family: Arial, Helvetica, sans-serif;
                }

                .mark {
                    padding: 0 0 16px;
                    font-size: 18px;
                    font-weight: bold;
                }

                .card {
                    padding: 32px;
                    background-color: var(--card);
                    border-radius: 8px;
                }

                .action {
                    background-color: var(--brand);
                    color: var(--on-brand);
                    border-radius: 6px;
                }

                .code {
                    font-size: 32px;
                    line-height: 40px;
                    font-weight: bold;
                    letter-spacing: 6px;
                }

                .note {
                    margin: 0;
                    color: var(--muted);
                    font-size: 14px;
                }

                """,
        };
        if (signIn)
        {
            files["SignInCode.razor"] = $$"""
                @inherits EmailTemplate<SignInCode, SignInCodeModel>

                <Layout Preview="Your sign-in code is inside.">
                    <Heading>Your sign-in code</Heading>
                    <Paragraph class="code">@Model.Code</Paragraph>
                    <Paragraph class="note">It works once, and expires soon. Didn't ask for it? Ignore this email.</Paragraph>
                </Layout>

                @code {
                    public override string Subject => "Your {{name}} sign-in code";

                    public override IEnumerable<EmailSample<SignInCodeModel>> Samples() =>
                    [
                        new("Code", new("123456")),
                    ];
                }

                """;
            files["SignInCodeModel.cs"] = $"namespace {name}.Emails;\n\npublic sealed record SignInCodeModel(string Code);\n";
            return files;
        }
        files["Welcome.razor"] = $$"""
            @inherits EmailTemplate<Welcome, WelcomeModel>

            <Layout Preview="Your account is ready.">
                <Heading>Welcome, @Model.Name</Heading>
                <Paragraph>Your account is ready.</Paragraph>
                <Button Href="@Model.Start.AbsoluteUri" class="action">Get started</Button>
            </Layout>

            @code {
                public override string Subject => $"Welcome to {{name}}, {Model.Name}";

                public override IEnumerable<EmailSample<WelcomeModel>> Samples() =>
                [
                    new("Ada", new("Ada", new("https://app.example/start"))),
                    new("Long name", new("Wolfeschlegelsteinhausenbergerdorff", new("https://app.example/start"))),
                ];
            }

            """;
        files["WelcomeModel.cs"] = $"namespace {name}.Emails;\n\npublic sealed record WelcomeModel(string Name, Uri Start);\n";
        return files;
    }

    [GeneratedRegex("""<(?<kind>PackageVersion|PackageReference)\s+Include="(?<package>[^"]+)"(?:[^>]*?\sVersion="(?<version>[^"]+)")?""")]
    private static partial Regex Item();
}
