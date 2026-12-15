using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate live</c>: a page in a web following a subscription in Contracts, the whole of write, signal,
/// subscription, push, fragment and morph: a list fragment loading the list operation that takes what the subscription
/// takes, the page's stream pushing it as the subscription says something changed, the page rendering it first and
/// following the stream, and a test of both against the stubbed platform. The one live page template; <c>generate web</c>
/// names it in its Next.
/// </summary>
internal static partial class GenerateLive
{
    public static Task<int> RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var page = args.Positional(1, "the page's name, as Notes");
        if (!PascalName().IsMatch(page))
        {
            throw new CliException($"'{page}' isn't a page's name. Fix: one PascalCase name for what it shows: Notes, OpenOrders.");
        }
        var from = args.Required("from", "the subscription the page follows, as Contracts declares it (WatchNotes)");
        var app = WebApp.Of(workingDirectory, "where its Contracts project declares the subscription");
        var web = Web.Choose(app, args.Option("web"));
        var contracts = ContractTypes.Read(app.Contracts);
        var subscription = Subscription(contracts, from);
        var list = List(contracts, subscription, args.Option("list"));
        var item = contracts.Find(subscription.Generic("ISubscription")!);
        var live = new Live(app, web, page, subscription, list, item, contracts);

        var plan = new GenerateAdapter.Plan(app.Root);
        live.Plan(plan);
        plan.Write();
        foreach (var change in plan.Changes)
        {
            output.WriteLine($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        var tests = $"\n  dotnet test --filter {Files.RootNamespace(app.Tests)}.{web.Short}.{page}PageTests   # its first paint and a push, against the platform stubbed on the wire";
        output.WriteLine($"""

            {page} is written: {live.Where} follows {subscription.Name} in {web.Project}, its list {list.Name}'s. Next:
              dotnet levee dev                   # then open {live.SamplePath}: a write that signals what {subscription.Name} watches pushes the list again{tests}
              dotnet levee generate action <Name> --on {page} --operation <Operation>   # a button on each row, sending the row's id and version
            """);
        Holes(live.Samples, plan.Display(live.TestFile), output);
        return Task.FromResult(0);
    }

    /// <summary>Each value the test's fixtures call a method for, which throws until it's written: what to write, and where.</summary>
    internal static void Holes(Samples samples, string test, TextWriter output)
    {
        foreach (var hole in samples.Holes)
        {
            output.WriteLine($"  Its test has no value of {hole.Member}: {hole.Why}. Fix: write {hole.Method} in {test}, returning the JSON the platform writes for one.");
        }
    }

    /// <summary>A fixture's declaration: a constant, or a property where a hole's method makes part of it.</summary>
    internal static string Fixture(string name, string json) => Samples.CSharp(json) is var (expression, constant) && constant
        ? $"private const string {name} = {expression};"
        : $"private static string {name} => {expression};";

    /// <summary>A subscription's stream as the platform writes it: its opening read, its end, then a change.</summary>
    internal static string Events(string opening, string change) => Opened(opening) + $"data: {change}\n\n";

    /// <summary>A subscription's stream as the platform writes it when nothing changes: its opening read, and its end.</summary>
    internal static string Opened(string opening) => $"data: {opening}\n\nevent: following\ndata:\n\n";

    /// <summary>The line <c>generate web</c> and <c>generate operation --subscription</c> end with: the command that writes a live page.</summary>
    internal static string Hint(WebApp app, string? web, string? subscription = null)
    {
        var flag = web is null ? "" : $" --web {web}";
        subscription ??= ContractTypes.Read(app.Contracts).Types.FirstOrDefault(t => t.Generic("ISubscription") is not null)?.Name;
        return subscription is not null
            ? $"dotnet levee generate live {PageFor(subscription)} --from {subscription}{flag}   # a page following {subscription}: the list in its first paint, pushed again as it changes"
            : $"dotnet levee generate live <Page> --from <Subscription>{flag}   # once Contracts has a subscription (generate operation --subscription): a page pushed as it changes";
    }

    /// <summary>The page a subscription suggests: WatchNotes is Notes.</summary>
    private static string PageFor(string subscription) =>
        subscription.StartsWith("Watch", StringComparison.Ordinal) && subscription.Length > 5 ? subscription[5..] : subscription;

    private static ContractTypes.Type Subscription(ContractTypes contracts, string name)
    {
        var subscriptions = contracts.Types.Where(t => t.Generic("ISubscription") is not null).ToList();
        var found = subscriptions.FirstOrDefault(t => t.Name == name);
        if (found is null)
        {
            throw new CliException(subscriptions.Count == 0
                ? $"Contracts declares no subscription, so there's no {name} for a page to follow; nothing was written. Fix: write it first, "
                    + $"dotnet levee generate operation notes.watch {name} --subscription --result NoteView --scoped-by Tenant --access member --summary \"...\", then run this again."
                : $"Contracts declares no subscription {name}; nothing was written. Fix: --from one it declares: {string.Join(", ", subscriptions.Select(s => s.Name))}.");
        }
        if (found.Positional is null)
        {
            throw new CliException($"{name} isn't a positional record, so what its route carries isn't clear; nothing was written. Fix: declare what it takes as the record's parameters, "
                + $"public sealed record {name}(string Tenant) : ISubscription<{found.Generic("ISubscription")}>, or {name}() for none.");
        }
        if (found.Positional.FirstOrDefault(m => !Routable.Contains(m.Type)) is { } unroutable)
        {
            throw new CliException($"{name}'s {unroutable.Name} is a {unroutable.Type}, which a page's route doesn't carry; nothing was written. Fix: a subscription a page follows takes "
                + "what its route says (string, Guid, int or long: string Tenant, Guid Board); one that takes more (a filter, a page) is a page written by hand, "
                + "following a signal with LiveEvent.Changed and Live=\"@...\" (docs/web.md#live-pages).");
        }
        return found;
    }

    /// <summary>
    /// The list the page shows and each push renders: an <c>IOperation&lt;IReadOnlyList&lt;TItem&gt;&gt;</c> taking exactly what
    /// the subscription takes, so the page's route fills both. None is refused with the command that writes it, rather than
    /// a fragment reading the subscription's own opening: that would open a stream per render, a second shape of the same page.
    /// </summary>
    private static ContractTypes.Type List(ContractTypes contracts, ContractTypes.Type subscription, string? named)
    {
        var item = subscription.Generic("ISubscription")!;
        var lists = contracts.Types.Where(t => t.Generic("IOperation") == $"IReadOnlyList<{item}>").ToList();
        var takes = Takes(subscription.Positional!);
        if (named is not null)
        {
            var chosen = contracts.Types.FirstOrDefault(t => t.Name == named)
                ?? throw new CliException($"Contracts declares no {named}; nothing was written. Fix: --list an operation it declares, answering IReadOnlyList<{item}>"
                    + (lists.Count > 0 ? $": {string.Join(", ", lists.Select(l => l.Name))}." : ", or leave --list out to be told how to add one."));
            if (!lists.Contains(chosen) || chosen.Positional is null || Takes(chosen.Positional) != takes)
            {
                throw new CliException($"{named} isn't a list the page can load: it's an IOperation<IReadOnlyList<{item}>> taking what {subscription.Name} takes ({Said(takes)}), so the page's route fills both. "
                    + $"Nothing was written. Fix: declare {named} so, or --list one that is.");
            }
            return chosen;
        }
        var matching = lists.Where(l => l.Positional is not null && Takes(l.Positional) == takes).ToList();
        return matching.Count switch
        {
            1 => matching[0],
            0 => throw new CliException($"Contracts has no list for the page's first paint and each push to load: an IOperation<IReadOnlyList<{item}>> taking what {subscription.Name} takes "
                + $"({Said(takes)}). Nothing was written. Fix: {Add(subscription, item)}, write its handler, then run this again; or --list one that takes the same."),
            _ => throw new CliException($"{string.Join(" and ", matching.Select(m => m.Name))} each list {item} taking what {subscription.Name} takes, so which the page loads isn't clear; "
                + $"nothing was written. Fix: --list {matching[0].Name}."),
        };
    }

    private static string Takes(IReadOnlyList<ContractTypes.Member> members) => string.Join(", ", members.Select(m => $"{m.Type} {m.Name}"));

    private static string Said(string takes) => takes.Length == 0 ? "nothing" : takes;

    /// <summary>How to add the list: the generate command when it can write one taking the same, else the record to declare.</summary>
    private static string Add(ContractTypes.Type subscription, string item)
    {
        var name = $"{Area(subscription.Operation ?? "items.watch")}.list";
        var type = subscription.Name.StartsWith("Watch", StringComparison.Ordinal) ? "List" + subscription.Name[5..] : "List" + subscription.Name;
        var members = subscription.Positional!;
        var scope = subscription.ScopeKey;
        var flag = scope is not null ? $"--scoped-by {scope}"
            : subscription.Attribute.Contains("CallerScoped = true", StringComparison.Ordinal) ? "--caller-scoped"
            : subscription.Attribute.Contains("Platform = true", StringComparison.Ordinal) ? "--platform"
            : "--unscoped";
        var generated = members.Count == 0 ? scope is null : members.Count == 1 && members[0].Type == "string" && members[0].Name == scope;
        return generated
            ? $"add it, dotnet levee generate operation {name} {type} --result \"IReadOnlyList<{item}>\" {flag} --access {subscription.Access ?? "<access>"} --summary \"...\""
            : $"declare it beside {subscription.Name}, [Operation(\"{name}\", \"{subscription.Access ?? "<access>"}\", Summary = \"...\")] public sealed record {type}({Takes(members)}) : IOperation<IReadOnlyList<{item}>>, scoped as {subscription.Name} is";
    }

    private static string Area(string operation) => operation.Split('.')[0];

    /// <summary>
    /// A row's DOM id, from its identity and the page: what the morph matches a pushed row by, so a row inserted above keeps the
    /// reader's focus on the row it was on. Null for a row with no identity it can name.
    /// </summary>
    /// <param name="part">What in the row it's the id of (a button's kebab name), or null for the row's own.</param>
    internal static string? RowId(string page, ContractTypes.Type? item, string? part = null) =>
        Identity(item) is { } identity ? $"@($\"{Kebab(page)}-{{item.{identity.Name}}}{(part is null ? "" : "-" + part)}\")" : null;

    /// <summary>The <paramref name="n"/>th sample row's id as <see cref="RowId"/> renders it, from the sample the fixtures hold; null where there's none.</summary>
    internal static string? SampleRowId(Samples samples, string page, ContractTypes.Type? item, int n)
    {
        if (item is null || Identity(item) is not { } identity)
        {
            return null;
        }
        try
        {
            var sample = JsonDocument.Parse(samples.Of(item, identity, n)).RootElement;
            return sample.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? $"{Kebab(page)}-{(sample.ValueKind == JsonValueKind.String ? sample.GetString() : sample.GetRawText())}"
                : null;
        }
        catch (JsonException)
        {
            // A value the fixtures leave to a method of the app's (a hole) has no sample to assert.
            return null;
        }
    }

    /// <summary>
    /// The member that tells a row from every other: its Id, or the one named for the row (TicketId on a TicketView). Another
    /// member named for an id (a TenantId) is shared by rows, so it's no row's identity.
    /// </summary>
    private static ContractTypes.Member? Identity(ContractTypes.Type? item)
    {
        if (item is null)
        {
            return null;
        }
        var stem = Regex.Replace(item.Name, "(View|Item|Row|Summary)$", "");
        return item.Members.FirstOrDefault(m => m.Name == "Id") ?? item.Members.FirstOrDefault(m => m.Name == $"{stem}Id" && !ContractTypes.IsList(m.Type));
    }

    /// <summary>The kebab-case of a PascalCase name: OpenOrders is open-orders.</summary>
    internal static string Kebab(string name) => string.Concat(name.Select((c, i) => char.IsUpper(c) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>What the web's _Imports.razor already say, so a component says only what they don't (a using said twice is a warning).</summary>
    internal static HashSet<string> Imports(string components)
    {
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { System.IO.Path.Combine(components, "_Imports.razor"), System.IO.Path.Combine(components, "..", "_Imports.razor") }.Where(File.Exists))
        {
            foreach (Match using_ in Using().Matches(File.ReadAllText(file)))
            {
                said.Add(using_.Groups[1].Value);
            }
        }
        return said;
    }

    /// <summary>A name as words: OpenOrders is Open orders.</summary>
    internal static string Words(string name)
    {
        var kebab = Kebab(name).Replace('-', ' ');
        return char.ToUpperInvariant(kebab[0]) + kebab[1..];
    }

    internal static string Argument(ContractTypes.Member m) => char.ToLowerInvariant(m.Name[0]) + m.Name[1..];

    internal static string Constraint(ContractTypes.Member m) => m.Type switch
    {
        "Guid" => ":guid",
        "int" => ":int",
        "long" => ":long",
        _ => "",
    };

    internal static string RouteSample(ContractTypes.Member m) => m.Type switch
    {
        "Guid" => "00000000-0000-0000-0000-000000000001",
        "int" or "long" => "1",
        _ => "acme",
    };

    private static readonly HashSet<string> Routable = new(StringComparer.Ordinal) { "string", "Guid", "int", "long" };

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex PascalName();

    /// <summary>
    /// The identity provider a test's web is given, never asked: a web that signs in through the Host reads it as it starts,
    /// one moved to it after its tests were written included, and a test's session is the web's own cookie.
    /// </summary>
    internal const string IdentitySettings = """

                web.UseSetting("Identity:Authority", "https://identity.test/");
                web.UseSetting("Identity:ClientId", "web");
                web.UseSetting("Identity:ClientSecret", "web-secret");
        """;

    /// <summary>The web a page is written into: the app's only one, or the one <c>--web</c> names.</summary>
    internal sealed record Web(string Csproj, string Project, string Short)
    {
        public string Dir => Path.GetDirectoryName(Csproj)!;

        /// <summary>Whether the web already declares a type of <paramref name="name"/>: a component in another folder, a class.</summary>
        public bool Taken(string name) =>
            Directory.EnumerateFiles(Dir, "*.*", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{System.IO.Path.DirectorySeparatorChar}bin{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{System.IO.Path.DirectorySeparatorChar}node_modules{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Any(f => (f.EndsWith(".razor", StringComparison.Ordinal) && System.IO.Path.GetFileNameWithoutExtension(f) == name)
                    || (f.EndsWith(".cs", StringComparison.Ordinal) && Regex.IsMatch(File.ReadAllText(f), $@"\b(class|record|struct|interface)\s+{Regex.Escape(name)}\b")));

        public static Web Choose(WebApp app, string? named)
        {
            var webs = app.Webs().Select(p => Of(app, p)).ToList();
            if (webs.Count == 0)
            {
                throw new CliException($"{app.Name} has no web to write the page into; nothing was written. Fix: write one first, dotnet levee generate web Site.");
            }
            if (named is null)
            {
                return webs.Count == 1 ? webs[0]
                    : throw new CliException($"{app.Name} has {webs.Count} webs ({string.Join(", ", webs.Select(w => w.Short))}), so which the page joins isn't clear; nothing was written. Fix: --web {webs[0].Short}.");
            }
            return webs.FirstOrDefault(w => w.Short == named || w.Project == named)
                ?? throw new CliException($"{app.Name} has no web {named}; nothing was written. Fix: --web one of {string.Join(", ", webs.Select(w => w.Short))}.");
        }

        private static Web Of(WebApp app, string csproj)
        {
            var project = Path.GetFileNameWithoutExtension(csproj);
            return new(csproj, project, project.StartsWith(app.Name + ".", StringComparison.Ordinal) ? project[(app.Name.Length + 1)..] : project);
        }
    }

    /// <summary>One live page's files, its Program's edit, and its test.</summary>
    private sealed class Live(WebApp app, Web web, string page, ContractTypes.Type subscription, ContractTypes.Type list, ContractTypes.Type? item, ContractTypes contracts)
    {
        private readonly IReadOnlyList<ContractTypes.Member> _route = subscription.Positional!;

        private string Route => "/" + Kebab(page) + string.Concat(_route.Select(m => $"/{{{Argument(m)}{Constraint(m)}}}"));

        private string FragmentRoute => "/" + Kebab(page) + string.Concat(_route.Select(m => $"/{{{Argument(m)}}}")) + "/list";

        private string Stream => "/" + Kebab(page) + string.Concat(_route.Select(m => m.Type == "string" ? $"/{{Uri.EscapeDataString({m.Name})}}" : $"/{{{m.Name}}}")) + "/stream";

        public string SamplePath => "/" + Kebab(page) + string.Concat(_route.Select(m => "/" + RouteSample(m)));

        private string ListComponent => $"{page}List";

        private string LiveClass => $"{page}Live";

        private string PageFile => Path.Combine(web.Dir, "Components", "Pages", $"{page}.razor");

        public string Where => Display(PageFile);

        public string TestFile { get; private set; } = "";

        public Samples Samples { get; } = new(contracts);

        private string Display(string path) => System.IO.Path.GetRelativePath(app.Root, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');

        private string Arguments => string.Join(", ", _route.Select(Argument));

        private string Parameters(string indent, bool required) => string.Join("\n\n", _route.Select(m =>
            $"{indent}[Parameter{(required ? ", EditorRequired" : "")}] public {m.Type} {m.Name} {{ get; set; }}{(m.Type == "string" ? " = \"\";" : "")}"));

        public void Plan(GenerateAdapter.Plan plan)
        {
            var components = System.IO.Path.Combine(web.Dir, "Components");
            var fragment = System.IO.Path.Combine(components, $"{ListComponent}.razor");
            var stream = System.IO.Path.Combine(web.Dir, $"{LiveClass}.cs");
            foreach (var (path, kind) in new[] { (PageFile, "page"), (fragment, "component"), (stream, "class") })
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(path);
                if (File.Exists(path) || web.Taken(name))
                {
                    throw new CliException($"{web.Project} already has a {kind} {name}; nothing was written. Fix: name the page another way "
                        + $"(dotnet levee generate live Open{page} --from {subscription.Name}), or move {name} aside first.");
                }
            }
            var program = System.IO.Path.Combine(web.Dir, "Program.cs");
            if (!File.Exists(program) || !MapLeveeWeb().IsMatch(Files.Lf(File.ReadAllText(program))))
            {
                throw new CliException($"{Display(program)} maps no app.MapLeveeWeb<App>(), beside which the page's stream is mapped; nothing was written. Fix: map the web's pages there "
                    + "(app.MapLeveeWeb<App>(), as generate web writes it), then run this again.");
            }
            string? stub = null;
            stub = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(app.Tests)!, "Webs", "StubPlatform.cs");
            if (File.Exists(stub) && !File.ReadAllText(stub).Contains("public void Stream(", StringComparison.Ordinal))
            {
                throw new CliException($"{Display(stub)} streams no subscription, which the page's test opens; nothing was written. Fix: move it aside and run this again, "
                    + "which writes it as generate web does now (Answer and Sent as they were, and Stream(subscription, events)), or add its Stream by hand.");
            }

            var imports = Imports(components);
            plan.Create(PageFile, PageMarkup());
            plan.Create(fragment, Fragment(imports));
            plan.Create(stream, StreamClass());
            plan.Edit(program, MapStream);
            GenerateWeb.BrowserTests(plan, app, signsIn: false);
            if (!File.Exists(stub))
            {
                plan.Create(stub!, GenerateWeb.Stub(Files.RootNamespace(app.Tests)));
            }
            var reference = System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(app.Tests)!, web.Csproj).Replace(System.IO.Path.DirectorySeparatorChar, '/');
            plan.Edit(app.Tests, text => text.Contains($"\"{reference}\"", StringComparison.Ordinal) ? text
                : GenerateAdapter.AddItem(text, "ProjectReference", $"""<ProjectReference Include="{reference}" />"""));
            TestFile = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(app.Tests)!, web.Short, $"{page}PageTests.cs");
            if (File.Exists(TestFile))
            {
                throw new CliException($"{Display(TestFile)} is already there; nothing was written. Fix: name the page another way, or move it aside first.");
            }
            plan.Create(TestFile, Test(Files.RootNamespace(app.Tests)));
        }

        private string PageMarkup() => $$"""
            @page "{{Route}}"
            <main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
                <h1 class="text-2xl font-semibold">{{Words(page)}}</h1>
                @* One stream per page. The list is the first paint, rendered with the page; each time {{subscription.Name}} says something changed, the stream renders it again as the page's caller and pushes it, and the region morphs it in. *@
                <HxLive Stream="{{(_route.Count == 0 ? Stream : $"@($\"{Stream}\")")}}">
                    <HxRegion Get="@{{ListComponent}}.For({{string.Join(", ", _route.Select(m => m.Name))}})" Push="@{{LiveClass}}.Changed" Rendered="true" id="{{Kebab(page)}}" />
                </HxLive>
            </main>
            {{(_route.Count == 0 ? "" : $"\n@code {{\n{Parameters("    ", required: false)}\n}}\n")}}
            """;

        private string Fragment(HashSet<string> imports)
        {
            string[] wanted = ["System.Globalization", "Levee", "Levee.Client", "Levee.Web", subscription.Namespace, list.Namespace, item?.Namespace ?? subscription.Namespace];
            var usings = string.Concat(wanted.Distinct(StringComparer.Ordinal).Where(u => !imports.Contains(u)).Select(u => $"@using {u}\n"));
            var members = item?.Members ?? [];
            var id = RowId(page, item) is { } row ? $" id=\"{row}\"" : "";
            var shown = members.Count == 0
                ? $"            <li{id} class=\"rounded-card bg-card p-4 text-card-foreground shadow-card\">@item</li>"
                : $$"""
                                <li{{id}} class="rounded-card bg-card p-4 text-card-foreground shadow-card">
                                    <dl class="flex flex-col gap-1">
                    {{string.Join("\n", members.Select(m => $"                    <div class=\"flex gap-2\"><dt class=\"text-muted-foreground\">{Words(m.Name)}</dt><dd>{Shown(m)}</dd></div>"))}}
                                    </dl>
                                </li>
                    """;
            return $$"""
                {{usings}}@attribute [Fragment("{{FragmentRoute}}")]
                @inherits Fragment<IReadOnlyList<{{subscription.Generic("ISubscription")}}>>
                @inject LeveeClient Platform

                @if (Data.Count == 0)
                {
                    <p class="text-muted-foreground">Nothing yet.</p>
                }
                else
                {
                    @* Each row's id is its identity's, so a push that inserts a row above morphs each row, and the focus in it, into its own. *@
                    <ul class="flex flex-col gap-2">
                        @foreach (var item in Data)
                        {
                {{shown}}
                        }
                    </ul>
                }

                @code {
                {{(_route.Count == 0 ? "" : Parameters("    ", required: true) + "\n\n")}}    // Sent as the page's caller before the list renders: for the page's first paint, and for each push its stream sends.
                    protected override Task<Result<IReadOnlyList<{{subscription.Generic("ISubscription")}}>>> LoadAsync(CancellationToken ct) =>
                        Platform.SendAsync(new {{list.Name}}({{string.Join(", ", _route.Select(m => m.Name))}}), ct);
                }

                """;
        }

        /// <summary>A member as the list shows it, plainly: an instant as a time the reader's zone can show, a list joined.</summary>
        private string Shown(ContractTypes.Member m)
        {
            if (m.Type is "DateTimeOffset" or "DateTime")
            {
                var time = $"""<time datetime="@(item.{m.Name}.ToString("O", CultureInfo.InvariantCulture))">@(item.{m.Name}.ToString("u", CultureInfo.InvariantCulture))</time>""";
                var prefix = GenerateWeb.Prefix(app.Name);
                var shared = System.IO.Path.Combine(app.Root, "src", $"{app.Name}.Web", "ui", "src", "elements", $"{prefix}-time.ts");
                return File.Exists(shared) ? $"<{prefix}-time>{time}</{prefix}-time>" : time;
            }
            return ContractTypes.IsList(m.Type) ? $"@string.Join(\", \", item.{m.Name})" : $"@item.{m.Name}";
        }

        private string StreamClass()
        {
            string[] usings = ["Levee.Client", "Levee.Web", subscription.Namespace, $"{web.Project}.Components"];
            return $$"""
                {{string.Concat(usings.Distinct(StringComparer.Ordinal).Select(u => $"using {u};\n"))}}
                namespace {{web.Project}};

                /// <summary>The {{page}} page's stream, and its event, named once for the stream that pushes and the region that follows it.</summary>
                internal static class {{LiveClass}}
                {
                    /// <summary>What the stream sends the list as, rendered again, each time {{subscription.Name}} says something changed.</summary>
                    public static SseEvent Changed { get; } = new("{{Kebab(page)}}");

                    /// <summary>
                    /// One stream per page, opened as the page's caller: what {{subscription.Name}} yields as it opens is skipped, and
                    /// once it follows the list is pushed only if it changed since the page's first paint; changes that come together
                    /// are one push.
                    /// </summary>
                    public static IEndpointRouteBuilder Map{{LiveClass}}(this IEndpointRouteBuilder app)
                    {
                        app.MapGet("{{Route}}/stream", ({{string.Concat(_route.Select(m => $"{m.Type} {Argument(m)}, "))}}LeveeClient platform) =>
                            platform.Live(new {{subscription.Name}}({{Arguments}}), LiveEvent.Push(Changed, {{ListComponent}}.For({{Arguments}}))));
                        return app;
                    }
                }

                """;
        }

        /// <summary>Program.cs with the stream mapped before the pages, and the web's namespace its extension is in.</summary>
        private string MapStream(string text)
        {
            var lines = text.Split('\n').ToList();
            var map = lines.FindIndex(l => MapLeveeWeb().IsMatch(l));
            var indent = lines[map][..(lines[map].Length - lines[map].TrimStart().Length)];
            var at = map;
            while (at > 0 && lines[at - 1].TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                at--;
            }
            var before = at - 1;
            while (before >= 0 && lines[before].Trim().Length == 0)
            {
                before--;
            }
            var call = $"{indent}app.Map{LiveClass}();";
            if (before >= 0 && MappedLive().IsMatch(lines[before]))
            {
                lines.Insert(before + 1, call);
            }
            else
            {
                lines.InsertRange(at, [call, ""]);
            }
            var own = $"using {web.Project};";
            if (!lines.Contains(own))
            {
                var components = lines.IndexOf($"using {web.Project}.Components;");
                var last = lines.FindLastIndex(l => l.StartsWith("using ", StringComparison.Ordinal) && l.EndsWith(';'));
                lines.Insert(components >= 0 ? components : last + 1, own);
            }
            return string.Join('\n', lines);
        }

        private string Test(string tests)
        {
            var listName = list.Served;
            var watchName = subscription.Served;
            // What the list shows of an item that tells one from another: text first, the most legible in a failure.
            var marker = item?.Members.FirstOrDefault(m => m.Type == "string") ?? item?.Members.FirstOrDefault(m => m.Type is "Guid" or "int" or "long");
            var one = Items(1);
            var two = Items(2);
            string Shows(string haystack, int n) => marker is null
                ? $"""Assert.DoesNotContain("Nothing yet.", {haystack}, StringComparison.Ordinal);"""
                : $"""Assert.Contains("<dd>{Plain(marker, n)}</dd>", {haystack}, StringComparison.Ordinal);""";
            return $$""""
                using System.Net;
                using Levee.Client;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Mvc.Testing;
                using Microsoft.AspNetCore.TestHost;
                using Microsoft.Extensions.DependencyInjection;
                using {{tests}}.Webs;

                namespace {{tests}}.{{web.Short}};

                /// <summary>
                /// The {{page}} page as a browser gets it, through the web's own composition, against a platform stubbed on the wire: its
                /// first paint the list {{listName}} answers, its stream pushing the list rendered again for a change {{watchName}}
                /// streams, and for what changed between the page's render and the stream's opening, and nothing when nothing did.
                /// </summary>
                public sealed class {{page}}PageTests : IAsyncDisposable
                {
                    // What {{listName}} answers, as the platform writes it: one item, then two.
                    {{Fixture("One", one)}}
                    {{Fixture("Two", two)}}

                    // What {{watchName}} streams: its opening read (an item the page rendered), its end, then a change.
                    {{Fixture("Changes", Events(Item(1), Item(2)))}}

                    // What {{watchName}} streams when nothing changes after it opens.
                    {{Fixture("Opening", Opened(Item(1)))}}

                    private readonly StubPlatform _platform = new();
                    private readonly WebApplicationFactory<{{web.Project}}.Entry> _web;

                    public {{page}}PageTests() => _web = new WebApplicationFactory<{{web.Project}}.Entry>().WithWebHostBuilder(web =>
                    {
                        web.UseEnvironment("Development");
                        web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");{{IdentitySettings}}
                        web.ConfigureTestServices(services => services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => _platform));
                    });

                    public ValueTask DisposeAsync() => _web.DisposeAsync();

                    private static CancellationToken Ct => TestContext.Current.CancellationToken;

                    [Fact]
                    public async Task The_page_renders_the_list_and_follows_its_stream()
                    {
                        _platform.Answer("{{listName}}", One);

                        var page = await _web.CreateClient().GetStringAsync("{{SamplePath}}", Ct);

                        {{Shows("page", 1)}}
                        // The stream's URL says what the list showed, so the stream sends it again only if it changed since.
                        Assert.Contains("sse-connect=\"{{SamplePath}}/stream?levee-seen=", page, StringComparison.Ordinal);
                        Assert.Contains("sse-swap=\"{{Kebab(page)}}\"", page, StringComparison.Ordinal);
                        Assert.Equal("{{listName}}", Assert.Single(_platform.Sent));
                    }

                    [Fact]
                    public async Task A_change_pushes_the_list_rendered_again_and_what_the_page_shows_pushes_nothing()
                    {
                        _platform.Answer("{{listName}}", One);
                        var page = await _web.CreateClient().GetStringAsync("{{SamplePath}}", Ct);
                        _platform.Stream("{{watchName}}", Opening);

                        var opened = await _web.CreateClient().GetStringAsync(StreamOf(page), Ct);

                        // What it opened with, the page rendered: it reads the list as it follows, and sends nothing.
                        Assert.DoesNotContain("event: {{Kebab(page)}}\n", opened, StringComparison.Ordinal);
                        Assert.Equal(["{{listName}}", "{{watchName}}/events", "{{listName}}"], _platform.Sent);

                        _platform.Answer("{{listName}}", Two);
                        _platform.Stream("{{watchName}}", Changes);
                        var stream = await _web.CreateClient().GetStringAsync(StreamOf(page), Ct);

                        // One push for the change.
                        Assert.Equal(2, stream.Split("event: {{Kebab(page)}}\n").Length);
                        {{Shows("stream", 2)}}{{Keyed("stream")}}
                    }

                    [Fact]
                    public async Task A_write_between_the_pages_render_and_its_streams_opening_is_pushed_as_it_opens()
                    {
                        _platform.Answer("{{listName}}", One);
                        var page = await _web.CreateClient().GetStringAsync("{{SamplePath}}", Ct);
                        // Committed after the page rendered, before {{watchName}} watched: no change of its says so.
                        _platform.Answer("{{listName}}", Two);
                        _platform.Stream("{{watchName}}", Opening);

                        var stream = await _web.CreateClient().GetStringAsync(StreamOf(page), Ct);

                        Assert.Equal(2, stream.Split("event: {{Kebab(page)}}\n").Length);
                        {{Shows("stream", 2)}}
                    }

                    // The stream's URL as the page wrote it, as the browser opens it.
                    private static string StreamOf(string page)
                    {
                        var at = page.IndexOf("sse-connect=\"", StringComparison.Ordinal) + "sse-connect=\"".Length;
                        return WebUtility.HtmlDecode(page[at..page.IndexOf('"', at)]);
                    }{{Samples.Methods("    ")}}
                }

                """";
        }


        /// <summary>
        /// That each row pushed carries its identity's id, which the morph matches it by: without it, a row inserted above moves
        /// the reader's focus to another row's button.
        /// </summary>
        private string Keyed(string haystack) => SampleRowId(Samples, page, item, 1) is not { } first ? "" : $"""

                    // Each row by its identity's id, so the morph keeps the reader's focus on the row it was on as one is inserted above.
                    Assert.Contains("id=\"{first}\"", {haystack}, StringComparison.Ordinal);
                    Assert.Contains("id=\"{SampleRowId(Samples, page, item, 2)}\"", {haystack}, StringComparison.Ordinal);
            """;

        /// <summary>The list's answer of <paramref name="count"/> items.</summary>
        private string Items(int count) => "[" + string.Join(",", Enumerable.Range(1, count).Select(Item)) + "]";

        /// <summary>The <paramref name="n"/>th item as the platform writes it: each member it can make a value of, camelCase.</summary>
        private string Item(int n) => item is null ? "{}" : Samples.Of(item, n);

        /// <summary>A marker member's value as the list shows it.</summary>
        private static string Plain(ContractTypes.Member m, int n) => m.Type switch
        {
            "string" => $"{m.Name} {n}",
            "Guid" => ContractTypes.SampleGuid(n),
            _ => n.ToString(CultureInfo.InvariantCulture),
        };

    }

    [GeneratedRegex(@"^\s*app\.MapLeveeWeb<\w+>\(\);", RegexOptions.Multiline)]
    private static partial Regex MapLeveeWeb();

    [GeneratedRegex(@"^\s*app\.Map\w+Live\(\);\s*$")]
    private static partial Regex MappedLive();

    [GeneratedRegex(@"^@using\s+([\w.]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex Using();
}
