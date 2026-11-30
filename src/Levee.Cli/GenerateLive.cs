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
        var tests = app.Tests is null ? "" : $"\n  dotnet test --filter {Files.RootNamespace(app.Tests)}.{web.Short}.{page}PageTests   # its first paint and a push, against the platform stubbed on the wire";
        output.WriteLine($"""

            {page} is written: {live.Where} follows {subscription.Name} in {web.Project}, its list {list.Name}'s. Next:
              dotnet levee dev                   # then open {live.SamplePath}: a write that signals what {subscription.Name} watches pushes the list again{tests}
            """);
        foreach (var missing in live.Unsampled)
        {
            output.WriteLine($"  Its test's {item?.Name} leaves {missing} null, which this can't write a value of: give it one in {plan.Display(live.TestFile)} before running it.");
        }
        return Task.FromResult(0);
    }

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

    /// <summary>The kebab-case of a PascalCase name: OpenOrders is open-orders.</summary>
    internal static string Kebab(string name) => string.Concat(name.Select((c, i) => char.IsUpper(c) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(c) : c.ToString()));

    private static readonly HashSet<string> Routable = new(StringComparer.Ordinal) { "string", "Guid", "int", "long" };

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex PascalName();

    /// <summary>The web a page is written into: the app's only one, or the one <c>--web</c> names.</summary>
    internal sealed record Web(string Csproj, string Project, string Short)
    {
        public string Dir => Path.GetDirectoryName(Csproj)!;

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

        public List<string> Unsampled { get; } = [];

        private string Display(string path) => System.IO.Path.GetRelativePath(app.Root, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');

        private static string Argument(ContractTypes.Member m) => char.ToLowerInvariant(m.Name[0]) + m.Name[1..];

        private static string Constraint(ContractTypes.Member m) => m.Type switch
        {
            "Guid" => ":guid",
            "int" => ":int",
            "long" => ":long",
            _ => "",
        };

        private static string RouteSample(ContractTypes.Member m) => m.Type switch
        {
            "Guid" => "00000000-0000-0000-0000-000000000001",
            "int" or "long" => "1",
            _ => "acme",
        };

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
                if (File.Exists(path) || Taken(name))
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
            if (app.Tests is not null)
            {
                stub = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(app.Tests)!, "Webs", "StubPlatform.cs");
                if (File.Exists(stub) && !File.ReadAllText(stub).Contains("public void Stream(", StringComparison.Ordinal))
                {
                    throw new CliException($"{Display(stub)} streams no subscription, which the page's test opens; nothing was written. Fix: move it aside and run this again, "
                        + "which writes it as generate web does now (Answer and Sent as they were, and Stream(subscription, events)), or add its Stream by hand.");
                }
            }

            var imports = Imports(components);
            plan.Create(PageFile, PageMarkup());
            plan.Create(fragment, Fragment(imports));
            plan.Create(stream, StreamClass());
            plan.Edit(program, MapStream);
            if (app.Tests is not null)
            {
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
        }

        /// <summary>Whether the web already declares a type of <paramref name="name"/>: a component in another folder, a class.</summary>
        private bool Taken(string name) =>
            Directory.EnumerateFiles(web.Dir, "*.*", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{System.IO.Path.DirectorySeparatorChar}bin{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{System.IO.Path.DirectorySeparatorChar}node_modules{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Any(f => (f.EndsWith(".razor", StringComparison.Ordinal) && System.IO.Path.GetFileNameWithoutExtension(f) == name)
                    || (f.EndsWith(".cs", StringComparison.Ordinal) && Regex.IsMatch(File.ReadAllText(f), $@"\b(class|record|struct|interface)\s+{Regex.Escape(name)}\b")));

        /// <summary>What the web's _Imports.razor already say, so a component says only what they don't (a using said twice is a warning).</summary>
        private static HashSet<string> Imports(string components)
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

        private string PageMarkup() => $$"""
            @page "{{Route}}"
            <main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
                <h1 class="text-2xl font-semibold">{{Words(page)}}</h1>
                @* One stream per page. The list is the first paint; each time {{subscription.Name}} says something changed, the stream renders it again as the page's caller and pushes it, and the region morphs it in. *@
                <HxLive Stream="{{(_route.Count == 0 ? Stream : $"@($\"{Stream}\")")}}">
                    <HxRegion Get="@{{ListComponent}}.For({{string.Join(", ", _route.Select(m => m.Name))}})" Push="@{{LiveClass}}.Changed" id="{{Kebab(page)}}">
                        <{{ListComponent}}{{string.Concat(_route.Select(m => $" {m.Name}=\"@{m.Name}\""))}} />
                    </HxRegion>
                </HxLive>
            </main>
            {{(_route.Count == 0 ? "" : $"\n@code {{\n{Parameters("    ", required: false)}\n}}\n")}}
            """;

        private string Fragment(HashSet<string> imports)
        {
            string[] wanted = ["System.Globalization", "Levee", "Levee.Client", "Levee.Web", subscription.Namespace, list.Namespace, item?.Namespace ?? subscription.Namespace];
            var usings = string.Concat(wanted.Distinct(StringComparer.Ordinal).Where(u => !imports.Contains(u)).Select(u => $"@using {u}\n"));
            var members = item?.Members ?? [];
            var shown = members.Count == 0
                ? "            <li class=\"rounded-card bg-card p-4 text-card-foreground shadow-card\">@item</li>"
                : $$"""
                                <li class="rounded-card bg-card p-4 text-card-foreground shadow-card">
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
                    /// One stream per page, opened as the page's caller: what {{subscription.Name}} yields as it opens is what the page
                    /// rendered, so it sends nothing for it; changes that come together are one push.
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
            var listName = list.Operation ?? list.Name;
            var watchName = subscription.Operation ?? subscription.Name;
            // What the list shows of an item that tells one from another: text first, the most legible in a failure.
            var marker = item?.Members.FirstOrDefault(m => m.Type == "string") ?? item?.Members.FirstOrDefault(m => m.Type is "Guid" or "int" or "long");
            var one = Items(1);
            var two = Items(2);
            string Shows(string haystack, int n) => marker is null
                ? $"""Assert.DoesNotContain("Nothing yet.", {haystack}, StringComparison.Ordinal);"""
                : $"""Assert.Contains("<dd>{Plain(marker, n)}</dd>", {haystack}, StringComparison.Ordinal);""";
            return $$""""
                using Levee.Client;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Mvc.Testing;
                using Microsoft.AspNetCore.TestHost;
                using Microsoft.Extensions.DependencyInjection;
                using {{tests}}.Webs;

                namespace {{tests}}.{{web.Short}};

                /// <summary>
                /// The {{page}} page as a browser gets it, through the web's own composition, against a platform stubbed on the wire: its
                /// first paint the list {{listName}} answers, and a change {{watchName}} streams pushing the list rendered again.
                /// </summary>
                public sealed class {{page}}PageTests : IAsyncDisposable
                {
                    // What {{listName}} answers, as the platform writes it: one item, then two.
                    private const string One = """{{one}}""";
                    private const string Two = """{{two}}""";

                    // What {{watchName}} streams: its opening read (an item the page rendered), its end, then a change.
                    private const string Changes = "data: {{Escaped(Item(1))}}\n\nevent: following\ndata:\n\ndata: {{Escaped(Item(2))}}\n\n";

                    private readonly StubPlatform _platform = new();
                    private readonly WebApplicationFactory<{{web.Project}}.Entry> _web;

                    public {{page}}PageTests() => _web = new WebApplicationFactory<{{web.Project}}.Entry>().WithWebHostBuilder(web =>
                    {
                        web.UseEnvironment("Development");
                        web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");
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
                        Assert.Contains("sse-connect=\"{{SamplePath}}/stream\"", page, StringComparison.Ordinal);
                        Assert.Contains("sse-swap=\"{{Kebab(page)}}\"", page, StringComparison.Ordinal);
                        Assert.Equal("{{listName}}", Assert.Single(_platform.Sent));
                    }

                    [Fact]
                    public async Task A_change_pushes_the_list_rendered_again_and_what_it_opened_with_pushes_nothing()
                    {
                        _platform.Answer("{{listName}}", Two);
                        _platform.Stream("{{watchName}}", Changes);

                        var stream = await _web.CreateClient().GetStringAsync("{{SamplePath}}/stream", Ct);

                        // One push, the change's: what it opened with, the page rendered.
                        Assert.Equal(2, stream.Split("event: {{Kebab(page)}}\n").Length);
                        {{Shows("stream", 2)}}
                        Assert.Equal(["{{watchName}}/events", "{{listName}}"], _platform.Sent);
                    }
                }

                """";
        }

        private static string Escaped(string json) => json.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

        /// <summary>The list's answer of <paramref name="count"/> items.</summary>
        private string Items(int count) => "[" + string.Join(",", Enumerable.Range(1, count).Select(Item)) + "]";

        /// <summary>The <paramref name="n"/>th item as the platform writes it: each member it can make a value of, camelCase.</summary>
        private string Item(int n) => item is null ? "{}" : contracts.Sample(item, n, Unsampled) ?? "{}";

        /// <summary>A marker member's value as the list shows it.</summary>
        private static string Plain(ContractTypes.Member m, int n) => m.Type switch
        {
            "string" => $"{m.Name} {n}",
            "Guid" => ContractTypes.SampleGuid(n),
            _ => n.ToString(CultureInfo.InvariantCulture),
        };

        /// <summary>A name as words: OpenOrders is Open orders.</summary>
        private static string Words(string name)
        {
            var kebab = Kebab(name).Replace('-', ' ');
            return char.ToUpperInvariant(kebab[0]) + kebab[1..];
        }
    }

    [GeneratedRegex(@"^\s*app\.MapLeveeWeb<\w+>\(\);", RegexOptions.Multiline)]
    private static partial Regex MapLeveeWeb();

    [GeneratedRegex(@"^\s*app\.Map\w+Live\(\);\s*$")]
    private static partial Regex MappedLive();

    [GeneratedRegex(@"^@using\s+([\w.]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex Using();
}

/// <summary>The types an app's Contracts project declares, read from its source as the generators write them: names, members, bases.</summary>
internal sealed partial class ContractTypes(IReadOnlyList<ContractTypes.Type> types)
{
    internal sealed record Member(string Type, string Name);

    /// <summary>
    /// A declared type: its positional members (null when it has none in parentheses), every member (positional, then public
    /// properties), its bases, the [Operation] before it, and an enum's first member.
    /// </summary>
    internal sealed record Type(string Name, string Namespace, string Kind, IReadOnlyList<Member>? Positional, IReadOnlyList<Member> Members, string Bases,
        string Attribute, string? FirstValue, string Body)
    {
        /// <summary>The type argument of <paramref name="generic"/> among its bases, spaces removed: NoteView for ISubscription&lt;NoteView&gt;.</summary>
        public string? Generic(string generic)
        {
            var at = Regex.Match(Bases, $@"(?<!\w){Regex.Escape(generic)}\s*<");
            if (!at.Success)
            {
                return null;
            }
            var depth = 0;
            for (var i = at.Index + at.Length - 1; i < Bases.Length; i++)
            {
                depth += Bases[i] switch { '<' => 1, '>' => -1, _ => 0 };
                if (depth == 0)
                {
                    return Regex.Replace(Bases[(at.Index + at.Length)..i], @"\s+", "");
                }
            }
            return null;
        }

        /// <summary>The operation's name, its [Operation]'s first argument.</summary>
        public string? Operation => Literals().ElementAtOrDefault(0);

        /// <summary>What the caller needs, its [Operation]'s second argument.</summary>
        public string? Access => Literals().ElementAtOrDefault(1);

        /// <summary>The member its scope key reads, for a record that's an IScopedOperation.</summary>
        public string? ScopeKey => Regex.Match(Body, @"ScopeKey\s*=>\s*(\w+)") is { Success: true } key ? key.Groups[1].Value : null;

        private IEnumerable<string> Literals() => Regex.Matches(Attribute, "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value);
    }

    public IReadOnlyList<Type> Types { get; } = types;

    public Type? Find(string name) => Types.FirstOrDefault(t => t.Name == name.Split('.')[^1]);

    public static ContractTypes Read(string contracts)
    {
        var dir = Path.GetDirectoryName(contracts)!;
        var found = new List<Type>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var path = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (path.StartsWith("bin/", StringComparison.Ordinal) || path.StartsWith("obj/", StringComparison.Ordinal))
            {
                continue;
            }
            var text = File.ReadAllText(file);
            var ns = FileNamespace().Match(text) is { Success: true } n ? n.Groups[1].Value : "";
            var from = 0;
            foreach (Match declared in Declaration().Matches(text))
            {
                if (declared.Index < from)
                {
                    continue;
                }
                var at = declared.Index + declared.Length;
                var kind = Regex.Replace(declared.Groups["kind"].Value, @"\s+", " ");
                IReadOnlyList<Member>? positional = null;
                var rest = text[at..];
                var open = rest.TrimStart();
                at += rest.Length - open.Length;
                if (open.StartsWith('(') && Closing(text, at, '(', ')') is { } close)
                {
                    positional = Members(text[(at + 1)..close]);
                    at = close + 1;
                }
                var end = text.IndexOfAny(['{', ';'], at);
                end = end < 0 ? text.Length : end;
                var bases = text[at..end].Trim().TrimStart(':').Trim();
                var body = "";
                if (end < text.Length && text[end] == '{' && Closing(text, end, '{', '}') is { } bodyEnd)
                {
                    body = text[(end + 1)..bodyEnd];
                    end = bodyEnd;
                }
                var before = text[from..declared.Index];
                var attribute = before.LastIndexOf("[Operation(", StringComparison.Ordinal) is var a and >= 0 ? before[a..] : "";
                var properties = Property().Matches(body).Select(p => new Member(Regex.Replace(p.Groups["type"].Value, @"\s+", ""), p.Groups["name"].Value));
                var first = kind == "enum" ? Regex.Match(body, @"^\s*(?:\[[^\]]*\]\s*)*(\w+)") is { Success: true } e ? e.Groups[1].Value : null : null;
                found.Add(new(declared.Groups["name"].Value, ns, kind, positional, [.. positional ?? [], .. kind == "enum" ? [] : properties], bases, attribute, first, body));
                from = end + 1;
            }
        }
        return new(found);
    }

    /// <summary>Whether a member's type is a list of something, shown joined.</summary>
    public static bool IsList(string type) => type.EndsWith("[]", StringComparison.Ordinal) || ListType().IsMatch(type);

    public static string SampleGuid(int n) => $"00000000-0000-0000-0000-{n:D12}";

    /// <summary>
    /// <paramref name="type"/>'s <paramref name="n"/>th sample as the wire writes it, every member required: or null for a member
    /// it can't make a value of (a value object, a type declared elsewhere), named in <paramref name="unsampled"/>.
    /// </summary>
    public string? Sample(Type type, int n, List<string> unsampled, int depth = 0)
    {
        var members = type.Members.Select(m => $"\"{JsonNamingPolicy.CamelCase.ConvertName(m.Name)}\":{Value(type, m, n, unsampled, depth)}");
        return "{" + string.Join(",", members) + "}";
    }

    private string Value(Type owner, Member m, int n, List<string> unsampled, int depth)
    {
        var type = m.Type;
        if (type.EndsWith('?'))
        {
            return "null";
        }
        if (IsList(type))
        {
            return "[]";
        }
        switch (type)
        {
            case "string":
                return JsonSerializer.Serialize($"{m.Name} {n}");
            case "Guid":
                return $"\"{SampleGuid(n)}\"";
            case "int" or "long" or "short" or "byte" or "decimal" or "double" or "float":
                return n.ToString(CultureInfo.InvariantCulture);
            case "bool":
                return "true";
            case "DateTimeOffset" or "DateTime":
                return "\"2026-11-29T09:00:00+00:00\"";
            case "DateOnly":
                return "\"2026-11-29\"";
            case "TimeOnly":
                return "\"09:00:00\"";
            case "TimeSpan":
                return "\"00:05:00\"";
        }
        if (Find(type) is { } declared && depth < 3)
        {
            if (declared.Kind == "enum" && declared.FirstValue is { } value)
            {
                return $"\"{JsonNamingPolicy.CamelCase.ConvertName(value)}\"";
            }
            if (declared.Kind.StartsWith("record", StringComparison.Ordinal) && declared.Positional is not null && !Regex.IsMatch(declared.Attribute + declared.Body, @"\bValueObject\b"))
            {
                return Sample(declared, n, unsampled, depth + 1)!;
            }
        }
        if (n == 1)
        {
            unsampled.Add($"{owner.Name}.{m.Name} ({type})");
        }
        return "null";
    }

    /// <summary>The members a record's parentheses declare: each one's type and name, its attributes and default aside.</summary>
    private static List<Member> Members(string text)
    {
        var members = new List<Member>();
        foreach (var part in Split(text))
        {
            var member = Regex.Replace(part, @"\[[^\]]*\]", "").Split('=')[0].Trim();
            var space = member.LastIndexOf(' ');
            if (space > 0)
            {
                members.Add(new(Regex.Replace(member[..space], @"\s+", ""), member[(space + 1)..]));
            }
        }
        return members;
    }

    /// <summary>Text split at its commas outside brackets.</summary>
    private static IEnumerable<string> Split(string text)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '<' or '(' or '[' => 1, '>' or ')' or ']' => -1, _ => 0 };
            if (text[i] == ',' && depth == 0)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        if (text[start..].Trim().Length > 0)
        {
            yield return text[start..];
        }
    }

    private static int? Closing(string text, int open, char opening, char closing)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == opening)
            {
                depth++;
            }
            else if (text[i] == closing && --depth == 0)
            {
                return i;
            }
        }
        return null;
    }

    [GeneratedRegex(@"^namespace\s+([\w.]+)", RegexOptions.Multiline)]
    private static partial Regex FileNamespace();

    [GeneratedRegex(@"\bpublic\s+(?:(?:sealed|partial|readonly|abstract|static)\s+)*(?<kind>record\s+struct|record\s+class|record|class|struct|enum)\s+(?<name>[A-Z]\w*)\b")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\bpublic\s+(?:required\s+)?(?<type>[\w.<>,?\[\] ]+?)\s+(?<name>[A-Z]\w*)\s*\{\s*get\b")]
    private static partial Regex Property();

    [GeneratedRegex(@"^(?:IReadOnlyList|IReadOnlyCollection|IEnumerable|IList|ICollection|List|ImmutableArray|ImmutableList|ISet|HashSet|IReadOnlySet)<")]
    private static partial Regex ListType();
}
