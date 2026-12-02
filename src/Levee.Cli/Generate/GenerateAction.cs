using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate action</c>: a button on each row of a live list <c>generate live</c> wrote, sending one
/// operation with the row's identity and the version the reader saw, as a post fragment answering the list read again,
/// so its answer and what the page's stream pushes are the same render; and a test of the send, the push and a stale
/// version.
/// </summary>
[Brief("A button on each row of a live list (archive it, mark it done, set its status)",
    Shape = "Start from dotnet levee generate action Archive --on Notes --operation ArchiveNote, over a live page generate live wrote: a post fragment sending the operation as the page's caller, its input filled from the page's route, the row (its id, and the version the reader saw, the row's Version, into the member an IVersionedOperation's ExpectedVersion reads, whatever it's named) and --set, answering the list read again, which is what the stream pushes too; a stale version or a refusal answers that list, 422, saying why above it. The <HxButton Post=\"@Archive.For(Tenant, item.Id, item.Version)\"> goes inside the list's row, so each push renders it with the row's version as it is now.",
    Doc = "docs/web.md#Actions on a live list's rows")]
internal static partial class GenerateAction
{
    public const string Command = "generate action";

    public static Task<int> RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var name = args.Positional(1, "the action's name, as Archive");
        if (!PascalName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't an action's name. Fix: one PascalCase name for what its button does: Archive, MarkDone.");
        }
        var on = args.Required("on", "the live page whose rows it's on, as generate live wrote it (Notes)");
        var sends = args.Required("operation", "the operation each row's button sends, as Contracts declares it (ArchiveNote)");
        var app = WebApp.Of(workingDirectory, "where its Contracts project declares the operation");
        var web = GenerateLive.Web.Choose(app, args.Option("web"));
        var contracts = ContractTypes.Read(app.Contracts);
        var page = LivePage.Read(app, web, on, contracts);
        var operation = Operation(contracts, sends);
        var action = new Action(app, web, name, page, operation, contracts, args.Options("set"), args.Option("confirm"));

        var plan = new GenerateAdapter.Plan(app.Root);
        action.Plan(plan);
        plan.Write();
        foreach (var change in plan.Changes)
        {
            output.WriteLine($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        var tests = app.Tests is null ? "" : $"\n  dotnet test --filter {Files.RootNamespace(app.Tests)}.{web.Short}.{name}ActionTests   # it sends, the push renders the row again, a stale version answers the row as it is";
        output.WriteLine($"""

            {name} is written: each row of {page.List} sends {operation.Name}, answering the list read again. Next:
              dotnet levee dev                   # then open {page.SamplePath}: {GenerateLive.Words(name)} on a row, once {operation.Name}'s handler is written{tests}
            """);
        GenerateLive.Holes(action.Samples, plan.Display(action.TestFile), output);
        return Task.FromResult(0);
    }

    private static ContractTypes.Type Operation(ContractTypes contracts, string name)
    {
        var found = contracts.Types.FirstOrDefault(t => t.Name == name && t.Generic("IOperation") is not null);
        if (found is null)
        {
            throw new CliException(contracts.Types.Any(t => t.Name == name && t.Generic("ISubscription") is not null)
                ? $"{name} is a subscription, which streams what changes rather than changing it; nothing was written. Fix: --operation the write each row's button sends."
                : $"Contracts declares no operation {name}; nothing was written. Fix: --operation one it declares, or write it first: "
                    + $"dotnet levee generate operation <your-area>.<your-verb> {name} --writes --idempotency idempotent --scoped-by <YourScopeKey> --access <your-access> --summary \"<YourSummary>\", then give it the row's id.");
        }
        if (found.Positional is null)
        {
            throw new CliException($"{name} isn't a positional record, so what its button fills isn't clear; nothing was written. Fix: declare what it takes as the record's parameters, "
                + $"public sealed record {name}(<YourMembers>) : IOperation<{found.Generic("IOperation")}>.");
        }
        return found;
    }

    /// <summary>The live page <c>generate live</c> wrote: its list, the item each row shows, its route, and what its list and stream send.</summary>
    internal sealed class LivePage
    {
        public required string Name { get; init; }

        public required string List { get; init; }

        public required string ListFile { get; init; }

        public required string BasePath { get; init; }

        public required IReadOnlyList<ContractTypes.Member> Route { get; init; }

        public required ContractTypes.Type Item { get; init; }

        public required string ListOperation { get; init; }

        public required string Subscription { get; init; }

        public string SamplePath => Fill(BasePath);

        /// <summary>A route with the page's own values filled as its test samples them: /notes/{tenant} is /notes/acme.</summary>
        public string Fill(string route) =>
            RouteValue().Replace(route, m => Route.FirstOrDefault(r => string.Equals(r.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } member
                ? GenerateLive.RouteSample(member) : m.Value);

        public static LivePage Read(WebApp app, GenerateLive.Web web, string page, ContractTypes contracts)
        {
            var list = $"{page}List";
            var listFile = Path.Combine(web.Dir, "Components", $"{list}.razor");
            var liveFile = Path.Combine(web.Dir, $"{page}Live.cs");
            if (!File.Exists(listFile) || !File.Exists(liveFile))
            {
                var pages = Directory.EnumerateFiles(web.Dir, "*Live.cs").Select(f => Path.GetFileNameWithoutExtension(f)[..^4])
                    .Where(p => File.Exists(Path.Combine(web.Dir, "Components", $"{p}List.razor"))).Order(StringComparer.Ordinal).ToList();
                throw new CliException($"{web.Project} has no live page {page} (Components/{list}.razor and {page}Live.cs, as generate live writes them) whose rows a button goes on; nothing was written. Fix: "
                    + (pages.Count > 0 ? $"--on one it has: {string.Join(", ", pages)}." : $"write it first, dotnet levee generate live {page} --from <YourSubscription>, then this."));
            }
            var text = Files.Lf(File.ReadAllText(listFile));
            var unread = $"{Relative(app, listFile)} isn't a list as generate live writes it";
            var route = FragmentRoute().Match(text) is { Success: true } r ? r.Groups[1].Value
                : throw new CliException($"{unread}: it has no [Fragment] route; nothing was written. Fix: give it back its route, or write the button by hand (docs/web.md#actions-on-a-live-lists-rows).");
            var itemName = Inherits().Match(text) is { Success: true } i ? i.Groups[1].Value
                : throw new CliException($"{unread}: it isn't a Fragment<IReadOnlyList<TItem>>; nothing was written. Fix: write the button by hand (docs/web.md#actions-on-a-live-lists-rows).");
            var item = contracts.Find(itemName)
                ?? throw new CliException($"{unread}: its rows are {itemName}s, which Contracts doesn't declare; nothing was written. Fix: --on a page whose rows are a record Contracts declares.");
            var sent = Sends().Match(text) is { Success: true } s ? contracts.Find(s.Groups[1].Value) : null;
            var watched = Watches().Match(File.ReadAllText(liveFile)) is { Success: true } w ? contracts.Find(w.Groups[1].Value) : null;
            if (sent?.Operation is null || watched?.Operation is null)
            {
                throw new CliException($"{unread}: its list or its stream sends nothing Contracts declares (Platform.SendAsync(new ...) in {list}, platform.Live(new ...) in {page}Live.cs); "
                    + "nothing was written. Fix: give them back their operations, or write the button by hand (docs/web.md#actions-on-a-live-lists-rows).");
            }
            var parameters = Parameter().Matches(text).Select(p => new ContractTypes.Member(p.Groups["type"].Value, p.Groups["name"].Value)).ToList();
            var names = RouteValue().Matches(route).Select(m => m.Groups[1].Value).ToList();
            return new()
            {
                Name = page,
                List = list,
                ListFile = listFile,
                BasePath = route.EndsWith("/list", StringComparison.Ordinal) ? route[..^5] : route,
                Route = [.. names.Select(n => parameters.FirstOrDefault(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) ?? new("string", char.ToUpperInvariant(n[0]) + n[1..]))],
                Item = item,
                ListOperation = sent.Operation,
                Subscription = watched.Operation,
            };
        }
    }

    /// <summary>How one of the operation's members is filled: from the page's route, from the row, a value every button sends, or its default.</summary>
    private sealed record Filled(ContractTypes.Member Member, string From, string? Value = null, ContractTypes.Member? Row = null);

    /// <summary>One action's files, the list's edit, and its test.</summary>
    private sealed class Action
    {
        private readonly WebApp _app;
        private readonly GenerateLive.Web _web;
        private readonly string _name;
        private readonly LivePage _page;
        private readonly ContractTypes.Type _operation;
        private readonly ContractTypes _contracts;
        private readonly string? _confirm;
        private readonly IReadOnlyList<Filled> _filled;

        /// <summary>The operation's member that carries the version its caller saw, and the row's member it's filled from.</summary>
        private readonly ContractTypes.Member? _expected;
        private readonly ContractTypes.Member? _version;

        public Action(WebApp app, GenerateLive.Web web, string name, LivePage page, ContractTypes.Type operation, ContractTypes contracts, IReadOnlyList<string> sets, string? confirm)
        {
            (_app, _web, _name, _page, _operation, _contracts, _confirm) = (app, web, name, page, operation, contracts, confirm);
            Samples = new(contracts);
            _expected = operation.ExpectedVersion;
            if (operation.Versioned && _expected is null)
            {
                throw new CliException($"{operation.Name} is an IVersionedOperation, but none of its record's parameters is the version its caller saw (ExpectedVersion), so its button can't send the row's; "
                    + "nothing was written. Fix: declare it as one, uint ExpectedVersion, or map one to it: uint IVersionedOperation.ExpectedVersion => <YourVersionMember>;");
            }
            _filled = Fill(sets);
            _version = _expected is null ? null : _filled.First(f => f.Member == _expected).Row;
        }

        public Samples Samples { get; }

        public string TestFile { get; private set; } = "";

        private IEnumerable<Filled> Rows => _filled.Where(f => f.From == "row");

        private string Route => _page.BasePath + string.Concat(Rows.Select(f => $"/{{{GenerateLive.Argument(f.Member)}{GenerateLive.Constraint(f.Member)}}}")) + "/" + GenerateLive.Kebab(_name);

        /// <summary>Each member filled, or the refusal that names the one that can't be.</summary>
        private List<Filled> Fill(IReadOnlyList<string> sets)
        {
            var given = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var set in sets)
            {
                var at = set.IndexOf('=', StringComparison.Ordinal);
                var member = at > 0 ? _operation.Positional!.FirstOrDefault(m => m.Name == set[..at]) : null;
                if (member is null)
                {
                    throw new CliException($"--set {set} names no member of {_operation.Name}; nothing was written. Fix: --set Member=Value, one of {Said(_operation.Positional!)}.");
                }
                if (member == _expected)
                {
                    throw new CliException($"--set {member.Name} gives every row's button one version, which is no reader's; nothing was written. Fix: leave it out: "
                        + $"{_operation.Name} is held to the version the reader saw, which the button sends from the row ({_page.Item.Name}'s Version).");
                }
                given[member.Name] = Literal(member, set[(at + 1)..]);
            }
            var filled = new List<Filled>();
            foreach (var member in _operation.Positional!)
            {
                if (given.TryGetValue(member.Name, out var value))
                {
                    filled.Add(new(member, "set", value));
                }
                else if (member != _expected && _page.Route.FirstOrDefault(r => string.Equals(r.Name, member.Name, StringComparison.OrdinalIgnoreCase) && r.Type == member.Type) is { } route)
                {
                    filled.Add(new(member, "route", route.Name));
                }
                // The version the reader saw is the row's Version, whatever the operation names it.
                else if ((_page.Item.Members.FirstOrDefault(m => m.Name == member.Name && m.Type == member.Type)
                    ?? (member == _expected ? _page.Item.Members.FirstOrDefault(m => m.Name == "Version" && m.Type == member.Type) : null)) is { } row)
                {
                    if (!Carried.Contains(row.Type))
                    {
                        throw new CliException($"{_operation.Name}'s {member.Name} is filled from the row's {row.Name}, a {row.Type}, which a button's URL doesn't carry; nothing was written. Fix: "
                            + $"name the row by what a route carries ({string.Join(", ", Carried)}: Guid Id), or write the button by hand, an HxButton posting to a fragment of your own (docs/web.md#actions-on-a-live-lists-rows).");
                    }
                    if (_page.Route.Any(r => string.Equals(r.Name, member.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new CliException($"{_operation.Name}'s {member.Name} is the row's, but the page's route has a {member.Name} of its own, so the button's URL would say it twice; nothing was written. "
                            + $"Fix: name one of them another way, then run this again.");
                    }
                    filled.Add(new(member, "row", Row: row));
                }
                else if (member == _expected)
                {
                    throw Unversioned(member);
                }
                else if (member.Defaulted)
                {
                    filled.Add(new(member, "default"));
                }
                else
                {
                    // Suggested only where --set writes the member's type, so the suggestion is one it takes.
                    var set = Settable(member) ? $"--set {member.Name}=<YourValue> for one every row's button sends, " : "";
                    throw new CliException($"{_operation.Name}'s {member.Type} {member.Name} is neither the page's route ({Said(_page.Route)}) nor a member of {_page.Item.Name} the row has "
                        + $"({Said(_page.Item.Members)}), so a row's button can't fill it; nothing was written. Fix: name it as {_page.Item.Name} does, "
                        + $"{set}or give it a default in {_operation.Name}.");
                }
            }
            return filled;
        }

        private CliException Unversioned(ContractTypes.Member version)
        {
            var item = _page.Item.Name;
            var other = _page.Item.Members.FirstOrDefault(m => m.Name == "Version");
            return new(other is null
                ? $"{_operation.Name} is held to the version its caller saw ({version.Name}), which its button sends from the row, but {item} has no {version.Type} Version; "
                    + $"nothing was written. Fix: add {version.Type} Version to {item}, the version its read answers with (the root's), then run this again."
                : $"{_operation.Name} is held to the version its caller saw ({version.Name}), which its button sends from the row's Version, but {item}'s Version is a {other.Type}, "
                    + $"not a {version.Type}; nothing was written. Fix: declare it {version.Type} Version in {item}, the version its read answers with (the root's), then run this again.");
        }

        private bool Settable(ContractTypes.Member member) => GenerateAction.Settable(_contracts, member);

        private string Literal(ContractTypes.Member member, string value) =>
            GenerateAction.Literal(_contracts, member, value, "write the button by hand (docs/web.md#actions-on-a-live-lists-rows)");

        public void Plan(GenerateAdapter.Plan plan)
        {
            var components = Path.Combine(_web.Dir, "Components");
            var file = Path.Combine(components, $"{_name}.razor");
            if (File.Exists(file) || _web.Taken(_name) || _contracts.Types.Any(t => t.Name == _name))
            {
                throw new CliException($"{_name} is taken in {_web.Project} or its Contracts; nothing was written. Fix: name the action another way "
                    + $"(dotnet levee generate action {_name}{_page.Item.Name.Replace("View", "", StringComparison.Ordinal)} --on {_page.Name} --operation {_operation.Name}), or move {_name} aside first.");
            }
            var list = Files.Lf(File.ReadAllText(_page.ListFile));
            var button = Button(list);
            string? stub = null;
            if (_app.Tests is not null)
            {
                stub = Path.Combine(Path.GetDirectoryName(_app.Tests)!, "Webs", "StubPlatform.cs");
                if (File.Exists(stub) && !File.ReadAllText(stub).Contains("public void Refuse(", StringComparison.Ordinal))
                {
                    throw new CliException($"{Relative(_app, stub)} refuses nothing and keeps no input, which the action's test needs; nothing was written. Fix: move it aside and run this again, "
                        + "which writes it as generate web does now (Answer, Stream and Sent as they were, and Refuse(operation, error) and Inputs), or add them by hand.");
                }
                TestFile = Path.Combine(Path.GetDirectoryName(_app.Tests)!, _web.Short, $"{_name}ActionTests.cs");
                if (File.Exists(TestFile))
                {
                    throw new CliException($"{Relative(_app, TestFile)} is already there; nothing was written. Fix: name the action another way, or move it aside first.");
                }
            }

            plan.Create(file, Fragment(GenerateLive.Imports(components)));
            plan.Edit(_page.ListFile, _ => button);
            if (_app.Tests is not null)
            {
                if (!File.Exists(stub))
                {
                    plan.Create(stub!, GenerateWeb.Stub(Files.RootNamespace(_app.Tests)));
                }
                var reference = Path.GetRelativePath(Path.GetDirectoryName(_app.Tests)!, _web.Csproj).Replace(Path.DirectorySeparatorChar, '/');
                plan.Edit(_app.Tests, text => text.Contains($"\"{reference}\"", StringComparison.Ordinal) ? text
                    : GenerateAdapter.AddItem(text, "ProjectReference", $"""<ProjectReference Include="{reference}" />"""));
                plan.Create(TestFile, Test(Files.RootNamespace(_app.Tests)));
            }
        }

        /// <summary>The list with the button at the end of each row: before the last tag its foreach's body closes.</summary>
        private string Button(string list)
        {
            var lines = list.Split('\n').ToList();
            var loop = lines.FindIndex(l => ForEach().IsMatch(l));
            var open = loop < 0 ? -1 : lines.FindIndex(loop + 1, l => l.Trim().Length > 0);
            int? close = null;
            if (open >= 0 && lines[open].Trim() == "{")
            {
                var indent = Indent(lines[open]);
                close = lines.FindIndex(open + 1, l => l.Trim() == "}" && Indent(l) == indent) is var c and >= 0 ? c : null;
            }
            var last = close is { } end ? lines.FindLastIndex(end - 1, end - open - 1, l => l.TrimStart().StartsWith("</", StringComparison.Ordinal)) : -1;
            if (last < 0)
            {
                throw new CliException($"{Relative(_app, _page.ListFile)} has no row a button goes in (an <li> inside @foreach (var item in Data), as generate live writes it); nothing was written. "
                    + $"Fix: put the row back in that shape, or write the button by hand, <HxButton Post=\"@{_name}.For({Arguments()})\">{GenerateLive.Words(_name)}</HxButton> in each row, and its fragment as docs/web.md#actions-on-a-live-lists-rows says.");
            }
            var confirm = _confirm is { Length: > 0 } asked ? $" Confirm=\"{asked.Replace("\"", "&quot;", StringComparison.Ordinal)}\"" : "";
            // Its id is its row's and its own, so focus on it stays on it as pushes insert rows above.
            var id = GenerateLive.RowId(_page.Name, _page.Item, GenerateLive.Kebab(_name)) is { } row ? $" id=\"{row}\"" : "";
            lines.Insert(last, $"{Indent(lines[last])}    <HxButton Post=\"@{_name}.For({Arguments()})\"{id}{confirm} class=\"self-start text-sm text-muted-foreground\">{GenerateLive.Words(_name)}</HxButton>");
            return string.Join('\n', lines);
        }

        private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

        /// <summary>What a row's button fills its URL with: the list's own route values, then the row's.</summary>
        private string Arguments() => string.Join(", ", _page.Route.Select(r => r.Name).Concat(Rows.Select(f => $"item.{f.Row!.Name}")));

        private string Fragment(HashSet<string> imports)
        {
            var result = _operation.Generic("IOperation")!;
            var resultNamespaces = (GenerateOperation.TypeNames(result) ?? []).Select(n => _contracts.Find(n)?.Namespace).OfType<string>();
            // A --set enum is written as its type's member, which may be declared outside the operation's namespace (a Kernel's).
            var setNamespaces = _filled.Where(f => f.From == "set").Select(f => _contracts.Find(f.Member.Type.TrimEnd('?'))?.Namespace).OfType<string>();
            string[] wanted = ["Levee", "Levee.Client", "Levee.Web", _operation.Namespace, .. resultNamespaces, .. setNamespaces];
            var usings = string.Concat(wanted.Distinct(StringComparer.Ordinal).Where(u => u.Length > 0 && !imports.Contains(u)).Select(u => $"@using {u}\n"));
            var parameters = _page.Route.Select(r => (r.Type, r.Name)).Concat(Rows.Select(f => (f.Member.Type, f.Member.Name)));
            var properties = string.Join("\n\n", parameters.Select(p => $"    [Parameter] public {p.Type} {p.Name} {{ get; set; }}{(p.Type == "string" ? " = \"\";" : "")}"));
            var send = $"Platform.SendAsync(new {_operation.Name}({Input()}), ct)";
            var load = _version is null
                ? $$"""
                    protected override Task<Result<{{result}}>> LoadAsync(CancellationToken ct) =>
                        {{send}};
                """
                : $$"""
                    // Held to the version the row showed: one that moved on since changes nothing, and the list read again shows the row as it is now.
                    protected override async Task<Result<{{result}}>> LoadAsync(CancellationToken ct)
                    {
                        var sent = await {{send}};
                        return sent.Error is { Code: LeveeErrors.Stale } ? Refuse({{JsonSerializer.Serialize(GenerateLive.Argument(_expected!))}}, {{JsonSerializer.Serialize(Stale)}}) : sent;
                    }
                """;
            return $$"""
                {{usings}}@attribute [Fragment("{{Route}}", Method = FragmentMethod.Post)]
                @inherits Fragment<{{result}}>
                @inject LeveeClient Platform

                @* The button's region is the page's list: its answer is the list read again as the page's caller, as the stream pushes it, so the two agree. Refused, it says why above it. *@
                @if (Refused is not null)
                {
                    <p role="alert" class="rounded-card bg-destructive p-2 text-sm text-destructive-foreground">@Refused.Message</p>
                }
                <{{_page.List}}{{string.Concat(_page.Route.Select(r => $" {r.Name}=\"@{r.Name}\""))}} />

                @code {
                {{properties}}

                {{load}}
                }

                """;
        }

        /// <summary>The operation's input: positional while every member is given, named once one is left to its default.</summary>
        private string Input()
        {
            var named = _filled.Any(f => f.From == "default");
            return string.Join(", ", _filled.Where(f => f.From != "default").Select(f =>
                (named ? $"{f.Member.Name}: " : "") + (f.From switch { "set" => f.Value!, "route" => f.Value!, _ => f.Member.Name })));
        }

        private string Stale => $"This {Noun} changed since you saw it, so nothing was done: here it is as it is now.";

        /// <summary>What a row is, in words: NoteView is note.</summary>
        private string Noun => GenerateLive.Words(Regex.Replace(_page.Item.Name, "(View|Item|Row|Summary)$", "") is { Length: > 0 } stem ? stem : _page.Item.Name).ToLowerInvariant();

        private string Test(string tests)
        {
            var item = _page.Item;
            var operation = _operation.Operation ?? _operation.Name;
            var list = _page.ListOperation;
            Dictionary<string, string>? moved = _version is null ? null : new(StringComparer.Ordinal) { [_version.Name] = Samples.Of(item, _version, 2) };
            var before = $"[{Samples.Of(item, 1)}]";
            var after = moved is null ? $"[{Samples.Of(item, 1)},{Samples.Of(item, 2)}]" : $"[{Samples.Of(item, 1, moved)}]";
            var change = moved is null ? Samples.Of(item, 2) : Samples.Of(item, 1, moved);
            var url = Url(1, null);
            // After the change: the row at its new version, or the row the list gained.
            var shown = moved is null ? Url(2, null) : Url(1, moved);
            var sent = string.Concat(Rows.Select(f => $"""

                        Assert.Contains({Samples.Literal($"\"{f.Member.WireName}\":{Samples.Of(item, f.Row!, 1)}")}, _platform.Inputs["{operation}"], StringComparison.Ordinal);
                """));
            // The button keeps its id across the push, its row's and its own, so the morph keeps the reader's focus on it.
            var kept = GenerateLive.SampleRowId(Samples, _page.Name, item, moved is null ? 2 : 1) is { } row
                ? $"\n            Assert.Contains(\"id=\\\"{row}-{GenerateLive.Kebab(_name)}\\\"\", stream, StringComparison.Ordinal);"
                : "";
            var stale = _version is null ? "" : $$"""


                    [Fact]
                    public async Task A_version_that_moved_on_answers_the_row_as_it_is_now_and_why_nothing_was_done()
                    {
                        var (client, token) = await Opened();
                        _platform.Refuse("{{operation}}", Error.Conflict(LeveeErrors.Stale, "It changed since it was read."));
                        _platform.Answer("{{list}}", After);

                        using var response = await client.SendAsync(Post("{{url}}", token), Ct);
                        var region = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                        Assert.Contains({{Samples.Literal(Stale)}}, region, StringComparison.Ordinal);
                        Assert.Contains("hx-post=\"{{shown}}\"", region, StringComparison.Ordinal);
                        Assert.Equal(["{{operation}}", "{{list}}"], _platform.Sent);
                    }
                """;
            return $$""""
                using System.Net;
                using Levee;
                using Levee.Client;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Mvc.Testing;
                using Microsoft.AspNetCore.TestHost;
                using Microsoft.Extensions.DependencyInjection;
                using {{tests}}.Webs;

                namespace {{tests}}.{{_web.Short}};

                /// <summary>
                /// {{_name}} on a row of the {{_page.Name}} page, through the web's own composition, against a platform stubbed on the wire:
                /// it sends {{operation}} with the row's {{string.Join(" and ", Rows.Select(f => f.Row!.Name))}}, its answer and the push
                /// that follows are the list rendered again{{(_version is null ? "" : ", and a version that moved on answers the row as it is now")}}.
                /// </summary>
                public sealed class {{_name}}ActionTests : IAsyncDisposable
                {
                    // What {{list}} answers, as the platform writes it: before the button is pressed, and after.
                    {{GenerateLive.Fixture("Before", before)}}
                    {{GenerateLive.Fixture("After", after)}}

                    // What {{operation}} answers.
                    {{GenerateLive.Fixture("Answered", Samples.Of(_operation.Generic("IOperation")!, 1))}}

                    // What {{_page.Subscription}} streams: its opening read (the row the page rendered), its end, then the change.
                    {{GenerateLive.Fixture("Changes", GenerateLive.Events(Samples.Of(item, 1), change))}}

                    private readonly StubPlatform _platform = new();
                    private readonly WebApplicationFactory<{{_web.Project}}.Entry> _web;

                    public {{_name}}ActionTests() => _web = new WebApplicationFactory<{{_web.Project}}.Entry>().WithWebHostBuilder(web =>
                    {
                        web.UseEnvironment("Development");
                        web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");
                        web.ConfigureTestServices(services => services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => _platform));
                    });

                    public ValueTask DisposeAsync() => _web.DisposeAsync();

                    private static CancellationToken Ct => TestContext.Current.CancellationToken;

                    [Fact]
                    public async Task Its_button_sends_the_row_and_is_answered_with_the_list_read_again()
                    {
                        var (client, token) = await Opened();
                        _platform.Answer("{{operation}}", Answered);
                        _platform.Answer("{{list}}", After);

                        using var response = await client.SendAsync(Post("{{url}}", token), Ct);
                        var region = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        Assert.Contains("hx-post=\"{{shown}}\"", region, StringComparison.Ordinal);
                        Assert.DoesNotContain("<html", region, StringComparison.Ordinal);
                        Assert.Equal(["{{operation}}", "{{list}}"], _platform.Sent);{{sent}}
                    }

                    [Fact]
                    public async Task The_change_it_makes_is_pushed_as_the_list_rendered_again_its_button_as_the_row_is_now()
                    {
                        _platform.Answer("{{list}}", After);
                        _platform.Stream("{{_page.Subscription}}", Changes);

                        var stream = await _web.CreateClient().GetStringAsync("{{_page.SamplePath}}/stream", Ct);

                        Assert.Equal(2, stream.Split("event: {{GenerateLive.Kebab(_page.Name)}}\n").Length);
                        Assert.Contains("hx-post=\"{{shown}}\"", stream, StringComparison.Ordinal);{{kept}}
                    }{{stale}}

                    [Fact]
                    public async Task A_refusal_answers_the_list_as_it_is_and_what_the_platform_said()
                    {
                        var (client, token) = await Opened();
                        _platform.Refuse("{{operation}}", Error.Validation("{{operation}}.refused", "Not now."));

                        using var response = await client.SendAsync(Post("{{url}}", token), Ct);
                        var region = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                        Assert.Contains("Not now.", region, StringComparison.Ordinal);
                        Assert.Contains("hx-post=\"{{url}}\"", region, StringComparison.Ordinal);
                        Assert.Equal(["{{operation}}", "{{list}}"], _platform.Sent);
                    }

                    /// <summary>The page as its reader opened it, each row's button rendered, and its antiforgery token, which htmx sends on a post.</summary>
                    private async Task<(HttpClient Client, string Token)> Opened()
                    {
                        _platform.Answer("{{list}}", Before);
                        var client = _web.CreateClient();
                        var page = await client.GetStringAsync("{{_page.SamplePath}}", Ct);
                        Assert.Contains("hx-post=\"{{url}}\"", page, StringComparison.Ordinal);
                        _platform.Sent.Clear();
                        const string Meta = "name=\"levee-antiforgery\" content=\"";
                        var start = page.IndexOf(Meta, StringComparison.Ordinal) + Meta.Length;
                        return (client, page[start..page.IndexOf('"', start)]);
                    }

                    private static HttpRequestMessage Post(string url, string token)
                    {
                        var request = new HttpRequestMessage(HttpMethod.Post, url);
                        request.Headers.Add("HX-Request", "true");
                        request.Headers.Add("RequestVerificationToken", token);
                        return request;
                    }{{Samples.Methods("    ")}}
                }

                """";
        }

        /// <summary>The action's URL for the <paramref name="n"/>th row, as its button renders it.</summary>
        private string Url(int n, Dictionary<string, string>? overrides) =>
            _page.SamplePath + string.Concat(Rows.Select(f => "/" + Uri.EscapeDataString(Plain(overrides is not null && overrides.TryGetValue(f.Row!.Name, out var given)
                ? given : Samples.Of(_page.Item, f.Row!, n))))) + "/" + GenerateLive.Kebab(_name);

        /// <summary>A sample's JSON as a URL carries it: text unquoted, a number as it is.</summary>
        private static string Plain(string json) => JsonDocument.Parse(json).RootElement is { ValueKind: JsonValueKind.String } text ? text.GetString()! : json;
    }

    /// <summary>Whether <c>--set</c> writes a value of the member's type, so a refusal may suggest it.</summary>
    internal static bool Settable(ContractTypes contracts, ContractTypes.Member member) =>
        member.Type.TrimEnd('?') is "string" or "bool" or "int" or "long" or "short" or "uint" or "ulong" or "ushort" or "byte" or "decimal" or "double" or "float" or "Guid"
        || contracts.Find(member.Type)?.Kind == "enum";

    /// <summary>A <c>--set</c> value, as C# writes it in the operation's member's type; <paramref name="byHand"/> is the Fix for a type it doesn't write.</summary>
    internal static string Literal(ContractTypes contracts, ContractTypes.Member member, string value, string byHand)
    {
        var type = member.Type.TrimEnd('?');
        var declared = contracts.Find(type);
        if (declared?.Kind == "enum")
        {
            return declared.Values.Contains(value)
                ? $"{type}.{value}"
                : throw new CliException($"--set {member.Name}={value} isn't a {type}; nothing was written. Fix: one of {string.Join(", ", declared.Values)}.");
        }
        var literal = type switch
        {
            "string" => JsonSerializer.Serialize(value),
            "bool" when value is "true" or "false" => value,
            "int" or "long" or "short" or "uint" or "ulong" or "ushort" or "byte" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) => value,
            "decimal" or "double" or "float" when decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _) => value + (type == "decimal" ? "m" : type == "float" ? "f" : ""),
            "Guid" when Guid.TryParse(value, out var id) => $"Guid.Parse(\"{id}\")",
            _ => null,
        };
        return literal ?? throw new CliException($"--set {member.Name}={value} isn't a {member.Type} this writes; nothing was written. Fix: a value of an enum, a bool, a number, "
            + $"text or a Guid; for any other, {byHand}.");
    }

    private static string Said(IReadOnlyList<ContractTypes.Member> members) => members.Count == 0 ? "nothing" : string.Join(", ", members.Select(m => $"{m.Type} {m.Name}"));

    private static string Relative(WebApp app, string path) => Path.GetRelativePath(app.Root, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>What a button's URL carries of a row, each read back by its fragment's parameter.</summary>
    private static readonly string[] Carried = ["string", "Guid", "int", "long", "uint", "ulong", "short", "ushort", "byte", "DateOnly"];

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex PascalName();

    [GeneratedRegex(@"@attribute\s+\[Fragment\(""([^""]+)""\)\]")]
    private static partial Regex FragmentRoute();

    [GeneratedRegex(@"@inherits\s+Fragment<IReadOnlyList<([\w.]+)>>")]
    private static partial Regex Inherits();

    [GeneratedRegex(@"Platform\.SendAsync\(\s*new\s+(\w+)\(")]
    private static partial Regex Sends();

    [GeneratedRegex(@"\.Live\(\s*new\s+(\w+)\(")]
    private static partial Regex Watches();

    [GeneratedRegex(@"\[Parameter[^\]]*\]\s*public\s+(?<type>[\w.?<>]+)\s+(?<name>\w+)\s*\{")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\{(\w+)(?::\w+)?\}")]
    private static partial Regex RouteValue();

    [GeneratedRegex(@"^\s*@foreach\s*\(\s*var\s+item\s+in\s+Data\s*\)\s*$")]
    private static partial Regex ForEach();
}
