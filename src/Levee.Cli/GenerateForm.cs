using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate form</c>: a form sending one operation, as every app writes one by hand: the post fragment and
/// its form, a field per input member the reader types (each read as its member's type, refused beside it when it
/// doesn't read), the platform's refusal by the keys it names its members by, what was typed kept across a 422, focus on
/// the first field refused, a typed event and a toast on success, the form placed on a page, and a test of the send, a
/// refusal and its keys.
/// </summary>
[Brief("A form whose input may be refused",
    Shape = "Start from dotnet levee generate form NewNote --operation CreateNote --on Notes: a post fragment, NewNote (Fragment<TResult>), sending the operation as the page's caller, its input from the page's route, --set and a field per member the reader types (read as its member's type, refused beside it when it doesn't read), each field named by the key the platform names that member by; refused (the web's check, or the platform's validation failure) it answers its form again, 422, what was typed kept, each error beside its field (aria-invalid, aria-describedby, so <levee-focus> moves to the first); done, it raises NewNoteEvents.Sent (an HxEvent<NewNoteSent> an element listens for) and a toast, and answers the form fresh. <NewNoteForm Tenant=\"@Tenant\" /> goes on the page.",
    Doc = "docs/web.md#Failures and 422")]
internal static partial class GenerateForm
{
    public const string Command = "generate form";

    public static Task<int> RunAsync(Args args, string workingDirectory, TextWriter output)
    {
        var name = args.Positional(1, "the form's name, as NewNote");
        if (!PascalName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't a form's name. Fix: one PascalCase name for what it does: NewNote, InviteMember.");
        }
        var sends = args.Required("operation", "the operation the form sends, as Contracts declares it (CreateNote)");
        var on = args.Option("on");
        if (on is not null && !PascalName().IsMatch(on))
        {
            throw new CliException($"'{on}' isn't a page's name. Fix: --on the PascalCase name of the page the form goes on, as Components/Pages names it, or a new one's.");
        }
        var app = WebApp.Of(workingDirectory, "where its Contracts project declares the operation");
        var web = GenerateLive.Web.Choose(app, args.Option("web"));
        var contracts = ContractTypes.Read(app.Contracts);
        var operation = Operation(contracts, sends);
        var page = on is null ? null : Page.Read(app, web, on, operation);
        var form = new Form(app, web, name, operation, page, contracts, args.Options("set"));

        var plan = new GenerateAdapter.Plan(app.Root);
        form.Plan(plan);
        plan.Write();
        foreach (var change in plan.Changes)
        {
            output.WriteLine($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        var tests = app.Tests is null ? "" : $"\n  dotnet test --filter {Files.RootNamespace(app.Tests)}.{web.Short}.{name}FormTests   # it sends, a refusal answers 422 beside its field, its fields are the operation's keys";
        var where = page is null
            ? $"Put <{form.Tag} /> on the page it belongs on, whose route has {form.RouteSaid}. Next:"
            : $"It's on {page.Name}. Next:";
        output.WriteLine($"""

            {name} is written: {name}Form sends {operation.Name}, refused beside each field, and raises {name}Events.Sent once it's done. {where}
              dotnet levee dev                   # then open {page?.SamplePath ?? "that page"}, once {operation.Name}'s handler is written{tests}
            An element listens for '{form.EventName}' (this.on(document, '{form.EventName}', (event) => ...)), its detail typed by the build from {name}Sent.
            """);
        foreach (var hole in form.Holes)
        {
            output.WriteLine($"  Its test has no value of {hole}");
        }
        GenerateLive.Holes(form.Samples, plan.Display(form.TestFile), output);
        return Task.FromResult(0);
    }

    private static ContractTypes.Type Operation(ContractTypes contracts, string name)
    {
        var found = contracts.Types.FirstOrDefault(t => t.Name == name && t.Generic("IOperation") is not null);
        if (found is null)
        {
            throw new CliException(contracts.Types.Any(t => t.Name == name && t.Generic("ISubscription") is not null)
                ? $"{name} is a subscription, which streams what changes rather than taking what a reader types; nothing was written. Fix: --operation the write the form sends."
                : $"Contracts declares no operation {name}; nothing was written. Fix: --operation one it declares, or write it first: "
                    + $"dotnet levee generate operation <your-area>.<your-verb> {name} --writes --idempotency <your-idempotency> --scoped-by <YourScopeKey> --access <your-access> --summary \"<YourSummary>\", "
                    + "then give it what the form takes.");
        }
        if (found.Positional is null)
        {
            throw new CliException($"{name} isn't a positional record, so which fields its form has isn't clear; nothing was written. Fix: declare what it takes as the record's parameters, "
                + $"public sealed record {name}(<YourMembers>) : IOperation<{found.Generic("IOperation")}>.");
        }
        if (found.Versioned || found.ExpectedVersion is not null)
        {
            throw new CliException($"{name} is held to the version its caller saw, which a form written blank has none of; nothing was written. Fix: a button on a live list's rows sends the row's "
                + $"(dotnet levee generate action <YourAction> --on <YourPage> --operation {name}), or write the form by hand from the read it edits, the version a hidden field "
                + "(docs/web.md#failures-and-422).");
        }
        return found;
    }

    /// <summary>The page the form goes on: one the web has, its route and the parameters it declares, or a new one.</summary>
    internal sealed class Page
    {
        public required string Name { get; init; }

        public required string File { get; init; }

        public required bool Exists { get; init; }

        /// <summary>Its route, as its <c>@page</c> says it, constraints and all.</summary>
        public required string Route { get; init; }

        public required IReadOnlyList<ContractTypes.Member> Values { get; init; }

        public string SamplePath => Sample(Route, Values);

        public static Page Read(WebApp app, GenerateLive.Web web, string name, ContractTypes.Type operation)
        {
            var file = Path.Combine(web.Dir, "Components", "Pages", $"{name}.razor");
            if (!System.IO.File.Exists(file))
            {
                // A new page's route carries the operation's scope, which no reader types.
                var scope = operation.ScopeKey is { } key ? operation.Positional!.FirstOrDefault(m => m.Name == key) : null;
                if (scope is not null && !Routable.Contains(scope.Type))
                {
                    throw new CliException($"{operation.Name}'s scope, {scope.Name}, is a {scope.Type}, which a page's route doesn't carry; nothing was written. Fix: --on a page of yours whose route has it, "
                        + "or write the form by hand (docs/web.md#failures-and-422).");
                }
                IReadOnlyList<ContractTypes.Member> values = scope is null ? [] : [scope];
                return new()
                {
                    Name = name,
                    File = file,
                    Exists = false,
                    Route = "/" + GenerateLive.Kebab(name) + string.Concat(values.Select(v => $"/{{{GenerateLive.Argument(v)}{GenerateLive.Constraint(v)}}}")),
                    Values = values,
                };
            }
            var text = Files.Lf(System.IO.File.ReadAllText(file));
            var route = PageRoute().Match(text) is { Success: true } r ? r.Groups[1].Value
                : throw new CliException($"{Relative(app, file)} has no @page route, so where the form posts isn't clear; nothing was written. Fix: --on a page with one, or a new page's name.");
            var parameters = Parameter().Matches(text).Select(p => new ContractTypes.Member(p.Groups["type"].Value, p.Groups["name"].Value)).ToList();
            return new()
            {
                Name = name,
                File = file,
                Exists = true,
                Route = route,
                Values = [.. RouteValue().Matches(route).Select(m => m.Groups[1].Value).Select(n =>
                    parameters.FirstOrDefault(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) ?? new("string", char.ToUpperInvariant(n[0]) + n[1..]))],
            };
        }
    }

    /// <summary>A route with its values filled as the test samples them: /notes/{tenant} is /notes/acme.</summary>
    private static string Sample(string route, IReadOnlyList<ContractTypes.Member> values) =>
        RouteValue().Replace(route, m => values.FirstOrDefault(v => string.Equals(v.Name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } value
            ? GenerateLive.RouteSample(value) : m.Value);

    /// <summary>How a field the reader types is shown and read back: its input, its parse, what it's refused with.</summary>
    private sealed record Field(ContractTypes.Member Member, string Kind, string Local, ContractTypes.Type? Declared = null, string? Format = null)
    {
        public bool Nullable => Member.Type.EndsWith('?');

        public string Type => Member.Type.TrimEnd('?');

        public string Wire => Member.WireName;

        public string Name => GenerateLive.Argument(Member);

        public bool Hidden => Kind == "id";
    }

    /// <summary>How one of the operation's members is filled: from the page's route, a value the form always sends, a field, or its default.</summary>
    private sealed record Filled(ContractTypes.Member Member, string From, string? Value = null, Field? Field = null);

    /// <summary>One form's files, the page's edit, and its test.</summary>
    private sealed class Form
    {
        private readonly WebApp _app;
        private readonly GenerateLive.Web _web;
        private readonly string _name;
        private readonly ContractTypes.Type _operation;
        private readonly Page? _page;
        private readonly ContractTypes _contracts;
        private readonly IReadOnlyList<ContractTypes.Member> _route;
        private readonly IReadOnlyList<Filled> _filled;

        public Form(WebApp app, GenerateLive.Web web, string name, ContractTypes.Type operation, Page? page, ContractTypes contracts, IReadOnlyList<string> sets)
        {
            (_app, _web, _name, _operation, _page, _contracts) = (app, web, name, operation, page, contracts);
            Samples = new(contracts);
            _route = page?.Values ?? (operation.ScopeKey is { } key && operation.Positional!.FirstOrDefault(m => m.Name == key) is { } scope && Routable.Contains(scope.Type) ? [scope] : []);
            _filled = Fill(sets);
        }

        public Samples Samples { get; }

        public string TestFile { get; private set; } = "";

        /// <summary>Each value the form's test types that it can't know a valid one of: what it is, and what to write.</summary>
        public List<string> Holes { get; } = [];

        public string EventName => $"{GenerateLive.Kebab(_name)}-sent";

        public string Tag => $"{_name}Form{string.Concat(_route.Select(r => $" {r.Name}=\"@{r.Name}\""))}";

        public string RouteSaid => _route.Count == 0 ? "anything" : string.Join(" and ", _route.Select(r => $"{{{GenerateLive.Argument(r)}}}"));

        private string FormId => GenerateLive.Kebab(_name);

        private IEnumerable<Field> Fields => _filled.Select(f => f.Field).OfType<Field>();

        private string Route => _page is not null
            ? _page.Route.TrimEnd('/') + "/" + GenerateLive.Kebab(_name)
            : "/" + GenerateLive.Kebab(_name) + string.Concat(_route.Select(v => $"/{{{GenerateLive.Argument(v)}{GenerateLive.Constraint(v)}}}"));

        /// <summary>Each member filled, or the refusal that names the one that can't be.</summary>
        private List<Filled> Fill(IReadOnlyList<string> sets)
        {
            var members = _operation.Positional!;
            var given = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var set in sets)
            {
                var at = set.IndexOf('=', StringComparison.Ordinal);
                var member = at > 0 ? members.FirstOrDefault(m => m.Name == set[..at]) : null;
                if (member is null)
                {
                    throw new CliException($"--set {set} names no member of {_operation.Name}; nothing was written. Fix: --set Member=Value, one of {Said(members)}.");
                }
                given[member.Name] = GenerateAction.Literal(_contracts, member, set[(at + 1)..], "write the form by hand (docs/web.md#failures-and-422)");
            }
            var filled = new List<Filled>();
            var locals = new HashSet<string>(["ct", "sent", "invalid"], StringComparer.Ordinal);
            foreach (var member in members)
            {
                if (given.TryGetValue(member.Name, out var value))
                {
                    filled.Add(new(member, "set", value));
                }
                else if (_route.FirstOrDefault(r => string.Equals(r.Name, member.Name, StringComparison.OrdinalIgnoreCase)) is { } route)
                {
                    if (route.Type != member.Type)
                    {
                        throw new CliException($"{_operation.Name}'s {member.Name} is a {member.Type}, but the page's route carries {route.Name} as a {route.Type}; nothing was written. "
                            + $"Fix: declare the page's {route.Name} as {member.Type}, or --set {member.Name}=<YourValue>.");
                    }
                    filled.Add(new(member, "route", route.Name));
                }
                else if (member.Name == _operation.ScopeKey)
                {
                    throw new CliException($"{_operation.Name}'s {member.Name} is its scope, which the page's route carries, never a field its reader types; nothing was written. "
                        + $"Fix: --on a page whose route has {{{GenerateLive.Argument(member)}}}, or a new page's name (dotnet levee generate form {_name} --operation {_operation.Name} --on <YourPage>), "
                        + "whose route carries it.");
                }
                else if (Kind(member, locals) is { } field)
                {
                    filled.Add(new(member, "field", Field: field));
                }
                else if (member.Defaulted)
                {
                    filled.Add(new(member, "default"));
                }
                else
                {
                    var set = GenerateAction.Settable(_contracts, member) ? $"--set {member.Name}=<YourValue> for one the form always sends, " : "";
                    throw new CliException($"{_operation.Name}'s {member.Type} {member.Name} is no field a reader types (text, a number, a bool, an enum, a date or time, a value object "
                        + $"that parses text, or the form's own Guid Id) and the page's route doesn't carry it; nothing was written. Fix: {set}give it a default in {_operation.Name}, "
                        + "or write the form by hand (docs/web.md#failures-and-422).");
                }
            }
            return filled;
        }

        /// <summary>The field a member is, by its type; null for one no reader types.</summary>
        private Field? Kind(ContractTypes.Member member, HashSet<string> locals)
        {
            var type = member.Type.TrimEnd('?');
            var declared = _contracts.Find(type);
            (string? kind, string? format) = type switch
            {
                "string" => ("text", null),
                "bool" => ("bool", null),
                "int" or "long" or "short" or "byte" or "sbyte" or "uint" or "ulong" or "ushort" => ("integer", null),
                "decimal" or "double" or "float" => ("number", null),
                "DateOnly" => ("date", null),
                "TimeOnly" => ("time", null),
                "DateTimeOffset" or "DateTime" => ("datetime", null),
                // The form's own id, rendered with it and kept across a 422: sent twice, the operation's own conflict.
                "Guid" when member.Name == "Id" && !member.Type.EndsWith('?') => ("id", null),
                _ when declared?.Kind == "enum" && declared.Values.Count > 0 => ("enum", null),
                _ when declared is not null && TextValue().IsMatch(declared.Attributes)
                    && Regex.IsMatch(declared.Body, $@"\bstatic\s+bool\s+TryParse\s*\(\s*string\?\s+\w+\s*,\s*out\s+{Regex.Escape(declared.Name)}\s+\w+\s*\)")
                    => ("value", FormatOf().Match(declared.Attributes) is { Success: true } f ? f.Groups[1].Value : null),
                _ => (null, null),
            };
            if (kind is null)
            {
                return null;
            }
            var local = GenerateLive.Argument(member);
            local = Keywords.Contains(local) ? "@" + local : local;
            while (!locals.Add(local))
            {
                local += "Read";
            }
            return new(member, kind, local, declared, format);
        }

        public void Plan(GenerateAdapter.Plan plan)
        {
            var components = Path.Combine(_web.Dir, "Components");
            var events = Path.Combine(_web.Dir, $"{_name}Events.cs");
            foreach (var taken in new[] { _name, $"{_name}Form", $"{_name}Events", $"{_name}Sent" })
            {
                if (File.Exists(Path.Combine(components, $"{taken}.razor")) || _web.Taken(taken) || _contracts.Types.Any(t => t.Name == taken))
                {
                    throw new CliException($"{taken} is taken in {_web.Project} or its Contracts; nothing was written. Fix: name the form another way "
                        + $"(dotnet levee generate form <YourForm> --operation {_operation.Name}), or move {taken} aside first.");
                }
            }
            if (_page is { Exists: false } && _web.Taken(_page.Name))
            {
                throw new CliException($"{_page.Name} is taken in {_web.Project}, though not as a page in Components/Pages; nothing was written. Fix: --on another page's name, or move {_page.Name} aside first.");
            }
            string? stub = null;
            if (_app.Tests is not null)
            {
                stub = Path.Combine(Path.GetDirectoryName(_app.Tests)!, "Webs", "StubPlatform.cs");
                if (File.Exists(stub) && !File.ReadAllText(stub).Contains("public void Refuse(", StringComparison.Ordinal))
                {
                    throw new CliException($"{Relative(_app, stub)} refuses nothing and keeps no input, which the form's test needs; nothing was written. Fix: move it aside and run this again, "
                        + "which writes it as generate web does now (Answer, Stream and Sent as they were, and Refuse(operation, error) and Inputs), or add them by hand.");
                }
                TestFile = Path.Combine(Path.GetDirectoryName(_app.Tests)!, _web.Short, $"{_name}FormTests.cs");
                if (File.Exists(TestFile))
                {
                    throw new CliException($"{Relative(_app, TestFile)} is already there; nothing was written. Fix: name the form another way, or move it aside first.");
                }
            }

            var imports = GenerateLive.Imports(components);
            plan.Create(Path.Combine(components, $"{_name}.razor"), Fragment(imports));
            plan.Create(Path.Combine(components, $"{_name}Form.razor"), FormMarkup(imports));
            plan.Create(events, Events());
            if (_page is { Exists: true })
            {
                var placed = Place(Files.Lf(File.ReadAllText(_page.File)));
                plan.Edit(_page.File, _ => placed);
            }
            else if (_page is not null)
            {
                plan.Create(_page.File, NewPage());
            }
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

        private static string Usings(HashSet<string> imports, params string[] wanted) =>
            string.Concat(wanted.Distinct(StringComparer.Ordinal).Where(u => u.Length > 0 && !imports.Contains(u)).Select(u => $"@using {u}\n"));

        private string Fragment(HashSet<string> imports)
        {
            var result = _operation.Generic("IOperation")!;
            var resultNamespaces = (GenerateOperation.TypeNames(result) ?? []).Select(n => _contracts.Find(n)?.Namespace).OfType<string>();
            var fields = Fields.ToList();
            var parses = fields.Where(f => f.Kind is not ("text" or "bool")).ToList();
            string[] wanted =
            [
                .. parses.Count > 0 ? ["System.Globalization"] : Array.Empty<string>(),
                "Levee", "Levee.Client", "Levee.Web", _operation.Namespace, .. resultNamespaces,
                .. fields.Select(f => f.Declared?.Namespace).OfType<string>(),
                .. _filled.Where(f => f.From == "set").Select(f => _contracts.Find(f.Member.Type)?.Namespace).OfType<string>(),
            ];
            var routeParameters = _route.Select(r => $"    [Parameter] public {r.Type} {r.Name} {{ get; set; }}{(r.Type == "string" ? " = \"\";" : "")}");
            var fieldParameters = fields.Select(f => $"    [Parameter] public string? {f.Member.Name} {{ get; set; }}");
            var parameters = string.Join("\n\n", routeParameters)
                + (fields.Count == 0 ? "" : (_route.Count > 0 ? "\n\n" : "")
                    + "    // The form's fields, by name, each read as text, so a refused form shows what was typed as it was typed.\n"
                    + string.Join("\n\n", fieldParameters));
            var refused = string.Concat(_route.Select(r => $" {r.Name}=\"@{r.Name}\"")) + string.Concat(fields.Select(f => $" {f.Member.Name}=\"@{f.Member.Name}\""));
            var fresh = string.Concat(_route.Select(r => $" {r.Name}=\"@{r.Name}\""));
            var checks = parses.Count == 0 ? "" : $$"""
                        var invalid = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                {{string.Join("\n", parses.Select(Parse))}}
                        if (invalid.Count > 0)
                        {
                            return Error.Validation(LeveeErrors.InvalidInput, "Some fields need another look.", invalid);
                        }

                """;
            var detail = Detail().Select(d => d.Value);
            return $$"""
                {{Usings(imports, wanted)}}@attribute [Fragment("{{Route}}", Method = FragmentMethod.Post)]
                @inherits Fragment<{{result}}>
                @inject LeveeClient Platform

                @* Answered in the form's place: refused, the form again as it was sent, 422, each error beside its field; done, the form fresh. *@
                @if (Refused is not null)
                {
                    <{{_name}}Form{{refused}} Refused="@Refused" />
                }
                else
                {
                    <{{_name}}Form{{fresh}} />
                }

                @code {
                {{parameters}}

                    // A field that doesn't read as its member's type is refused beside it; so is what the platform refuses (a validation
                    // failure), by the key it names the member by. Any other failure is the page's <levee-failure>.
                    protected override async Task<Result<{{result}}>> LoadAsync(CancellationToken ct)
                    {
                {{checks}}        var sent = await Platform.SendAsync(new {{_operation.Name}}({{Input()}}), ct);
                        if (sent.IsSuccess)
                        {
                            Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Done."))
                                .Trigger({{_name}}Events.Sent, new {{_name}}Sent({{string.Join(", ", detail)}}));
                        }
                        return sent;
                    }
                }

                """;
        }

        /// <summary>The statements that read a field as its member's type, refusing it beside the field when it doesn't.</summary>
        private static string Parse(Field f)
        {
            var parameter = f.Member.Name;
            string Read(string into) => f.Kind switch
            {
                "integer" => $"{f.Type}.TryParse({parameter}, NumberStyles.Integer, CultureInfo.InvariantCulture, out var {into})",
                "number" => $"{f.Type}.TryParse({parameter}, NumberStyles.{(f.Type == "decimal" ? "Number" : "Float | NumberStyles.AllowThousands")}, CultureInfo.InvariantCulture, out var {into})",
                "date" or "time" => $"{f.Type}.TryParse({parameter}, CultureInfo.InvariantCulture, DateTimeStyles.None, out var {into})",
                // A datetime-local field carries no zone: it's read as UTC.
                "datetime" => $"{f.Type}.TryParse({parameter}, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal{(f.Type == "DateTime" ? " | DateTimeStyles.AdjustToUniversal" : "")}, out var {into})",
                "enum" => $"Enum.TryParse<{f.Type}>({parameter}, out var {into}) && Enum.IsDefined({into})",
                "id" => $"Guid.TryParse({parameter}, out var {into})",
                _ => $"{f.Type}.TryParse({parameter}, out var {into})",
            };
            var said = f.Kind switch
            {
                "integer" => "Write a whole number",
                "number" => "Write a number",
                "date" => "Write a date",
                "time" => "Write a time",
                "datetime" => "Write a date and time",
                "enum" => "Choose one of its options",
                "id" => "This form has lost its id: load the page again",
                _ => $"Write a valid {GenerateLive.Words(f.Member.Name).ToLowerInvariant()}",
            };
            var refuse = $"invalid[\"{f.Wire}\"] = [\"{said}{(f.Nullable ? ", or leave it empty" : "")}.\"];";
            if (!f.Nullable)
            {
                return $$"""
                            if (!({{Read(f.Local)}}))
                            {
                                {{refuse}}
                            }
                    """;
            }
            var read = f.Local.TrimStart('@') + "Read";
            return $$"""
                        {{f.Type}}? {{f.Local}} = null;
                        if (!string.IsNullOrWhiteSpace({{parameter}}))
                        {
                            if ({{Read(read)}})
                            {
                                {{f.Local}} = {{read}};
                            }
                            else
                            {
                                {{refuse}}
                            }
                        }
                """;
        }

        /// <summary>What a filled member is sent as.</summary>
        private static string Value(Filled f) => f.From switch
        {
            "set" or "route" => f.Value!,
            _ => f.Field!.Kind switch
            {
                "text" => f.Field.Nullable ? $"(string.IsNullOrEmpty({f.Member.Name}) ? null : {f.Member.Name})" : $"{f.Member.Name} ?? \"\"",
                "bool" => $"{f.Member.Name} == \"true\"",
                _ => f.Field.Local,
            },
        };

        /// <summary>The operation's input: positional while every member is given, named once one is left to its default.</summary>
        private string Input()
        {
            var named = _filled.Any(f => f.From == "default");
            return string.Join(", ", _filled.Where(f => f.From != "default").Select(f => (named ? $"{f.Member.Name}: " : "") + Value(f)));
        }

        /// <summary>What the success event carries: what was sent that TypeScript reads as it is, an enum or a value object as its text.</summary>
        private IEnumerable<(string Type, string Name, string Value)> Detail()
        {
            foreach (var f in _filled.Where(f => f.From != "default"))
            {
                var type = f.Member.Type.TrimEnd('?');
                var nullable = f.Member.Type.EndsWith('?') ? "?" : "";
                var value = Value(f);
                if (Scalars.Contains(type))
                {
                    yield return (f.Member.Type, f.Member.Name, value);
                }
                else if (f.Field is { Kind: "enum" or "value" } || _contracts.Find(type)?.Kind == "enum")
                {
                    yield return ($"string{nullable}", f.Member.Name, nullable.Length > 0 ? $"{value}?.ToString()" : $"{value}.ToString()");
                }
            }
        }

        private string Events()
        {
            var members = Detail().Select(d => $"{d.Type} {d.Name}");
            return $$"""
                using Levee.Web;

                namespace {{_web.Project}};

                /// <summary>What {{_name}} tells the page once {{_operation.Name}} is done, named once for the form that raises it and the element that listens.</summary>
                internal static class {{_name}}Events
                {
                    /// <summary>Raised where the form was sent from, bubbling to the document: an element listens with this.on(document, '{{EventName}}', ...), typed by the build.</summary>
                    public static readonly HxEvent<{{_name}}Sent> Sent = new("{{EventName}}");
                }

                /// <summary>What the form sent, as TypeScript reads it.</summary>
                internal sealed record {{_name}}Sent({{string.Join(", ", members)}});

                """;
        }

        private string FormMarkup(HashSet<string> imports)
        {
            var fields = Fields.ToList();
            string[] wanted = ["Levee.Web", .. fields.Select(f => f.Declared?.Kind == "enum" ? f.Declared.Namespace : null).OfType<string>()];
            var shown = fields.Where(f => !f.Hidden).ToList();
            var markup = string.Concat(fields.Select(FieldMarkup));
            var parameters = _route.Select(r => $"    [Parameter, EditorRequired] public {r.Type} {r.Name} {{ get; set; }}{(r.Type == "string" ? " = \"\";" : "")}")
                .Concat(fields.Select(f => f.Hidden
                    ? $"    // A fresh form's own id; a refused one keeps the id it was sent with.\n    [Parameter] public string? {f.Member.Name} {{ get; set; }} = Guid.NewGuid().ToString();"
                    : $"    [Parameter] public string? {f.Member.Name} {{ get; set; }}"))
                .Append("    [Parameter] public FormRefusal? Refused { get; set; }");
            return $$"""
                {{Usings(imports, wanted)}}@* Posts to {{_name}}, and is answered in its own place: the form again, refused or fresh. Each field is named by its member's key, so what the platform refuses marks it. *@
                <HxForm Post="@{{_name}}.For({{string.Join(", ", _route.Select(r => r.Name))}})" id="{{FormId}}" class="flex flex-col gap-2 rounded-card bg-card p-4 text-card-foreground">
                    @if (Whole is not null)
                    {
                        <p role="alert" class="text-sm text-destructive">@Whole</p>
                    }
                {{markup}}    <button id="{{FormId}}-submit" type="submit" class="rounded-control bg-primary p-2 text-primary-foreground">{{GenerateLive.Words(_operation.Name)}}</button>
                </HxForm>

                @code {
                {{string.Join("\n\n", parameters)}}

                    // The keys the platform names the fields' members by, as the operation's input is written.
                    private static readonly string[] Shown = [{{string.Join(", ", shown.Select(f => $"\"{f.Wire}\""))}}];

                    private string? Error(string field) => Refused?.For(field);

                    private string Invalid(string field) => Error(field) is null ? "false" : "true";

                    // What the refusal says of the whole, when it names no field the form shows.
                    private string? Whole => Refused is not null && Array.TrueForAll(Shown, f => Error(f) is null) ? Refused.Message : null;
                }

                """;
        }

        private string FieldMarkup(Field f)
        {
            if (f.Hidden)
            {
                return $"""
                        @* Its own id, kept across a 422: sent twice, it's the operation's own conflict rather than a second write. *@
                        <input type="hidden" name="{f.Name}" value="@{f.Member.Name}" />

                    """;
            }
            var id = $"{FormId}-{GenerateLive.Kebab(f.Member.Name)}";
            var label = GenerateLive.Words(f.Member.Name);
            var aria = $"aria-invalid=\"@(Invalid(\"{f.Wire}\"))\" aria-describedby=\"{id}-error\"";
            const string Control = "rounded-control border border-input bg-background p-2";
            var input = f.Kind switch
            {
                "bool" => $"""
                        <label class="flex items-center gap-2 text-sm font-medium">
                            <input id="{id}" name="{f.Name}" type="checkbox" value="true" checked="@({f.Member.Name} == "true")" {aria} />
                            {label}
                        </label>
                    """,
                "enum" => $$"""
                        <label for="{{id}}" class="text-sm font-medium">{{label}}</label>
                        <select id="{{id}}" name="{{f.Name}}" {{aria}} class="{{Control}}">
                    {{(f.Nullable ? $"        <option value=\"\" selected=\"@(string.IsNullOrEmpty({f.Member.Name}))\">None</option>\n" : "")}}        @foreach (var option in Enum.GetNames<{{f.Type}}>())
                            {
                                <option value="@option" selected="@(option == {{f.Member.Name}})">@option</option>
                            }
                        </select>
                    """,
                _ => $"""
                        <label for="{id}" class="text-sm font-medium">{label}</label>
                        <input id="{id}" name="{f.Name}"{InputType(f)} value="@{f.Member.Name}" {aria}
                               class="{Control}" />
                    """,
            };
            var error = $"{f.Local.TrimStart('@')}Error";
            return $$"""
                {{input}}
                    @if (Error("{{f.Wire}}") is { } {{error}})
                    {
                        <p id="{{id}}-error" class="text-sm text-destructive">@{{error}}</p>
                    }

                """;
        }

        private static string InputType(Field f) => f.Kind switch
        {
            "integer" => " type=\"number\" step=\"1\" inputmode=\"numeric\"",
            "number" => " type=\"number\" step=\"any\" inputmode=\"decimal\"",
            "date" => " type=\"date\"",
            "time" => " type=\"time\"",
            "datetime" => " type=\"datetime-local\"",
            "value" when f.Format == "email" => " type=\"email\"",
            "value" when f.Format == "uri" => " type=\"url\"",
            _ => "",
        };

        private string NewPage()
        {
            var parameters = string.Join("\n\n", _route.Select(r => $"    [Parameter] public {r.Type} {r.Name} {{ get; set; }}{(r.Type == "string" ? " = \"\";" : "")}"));
            return $$"""
                @page "{{_page!.Route}}"
                <main class="mx-auto flex max-w-2xl flex-col gap-4 p-4">
                    <h1 class="text-2xl font-semibold">{{GenerateLive.Words(_page.Name)}}</h1>
                    <{{Tag}} />
                </main>
                {{(_route.Count == 0 ? "" : $"\n@code {{\n{parameters}\n}}\n")}}
                """;
        }

        /// <summary>The page with the form after its heading, or at the start of its main when it has none.</summary>
        private string Place(string page)
        {
            var lines = page.Split('\n').ToList();
            var heading = lines.FindIndex(l => l.Contains("</h1>", StringComparison.Ordinal));
            var main = lines.FindIndex(l => l.TrimStart().StartsWith("<main", StringComparison.Ordinal));
            if (heading >= 0)
            {
                lines.Insert(heading + 1, $"{Indent(lines[heading])}<{Tag} />");
            }
            else if (main >= 0)
            {
                lines.Insert(main + 1, $"{Indent(lines[main])}    <{Tag} />");
            }
            else
            {
                throw new CliException($"{Relative(_app, _page!.File)} has no <h1> or <main> the form goes after; nothing was written. Fix: put <{Tag} /> on it by hand, "
                    + $"or --on a page with one.");
            }
            return string.Join('\n', lines);
        }

        private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

        /// <summary>What the test types into a field, as the browser would post it, or the hole's method it calls; and what the platform reads of it.</summary>
        private (string Text, string? Json) Typed(Field f)
        {
            var words = $"{f.Member.Name} 1";
            return f.Kind switch
            {
                "text" => (Samples.Literal(words), JsonSerializer.Serialize(words)),
                "integer" => ("\"1\"", "1"),
                "number" => ("\"1.5\"", "1.5"),
                "bool" => ("\"true\"", "true"),
                "date" => ("\"2026-11-29\"", "\"2026-11-29\""),
                "time" => ("\"09:00\"", null),
                "datetime" => ("\"2026-11-29T09:00\"", null),
                "enum" => ($"\"{f.Declared!.FirstValue}\"", $"\"{JsonNamingPolicy.CamelCase.ConvertName(f.Declared!.FirstValue!)}\""),
                "id" => ($"\"{ContractTypes.SampleGuid(1)}\"", $"\"{ContractTypes.SampleGuid(1)}\""),
                _ when f.Format == "email" => ($"\"{f.Member.Name.ToLowerInvariant()}1@example.com\"", null),
                _ when f.Format == "uri" => ("\"https://example.com/1\"", null),
                _ when !Regex.IsMatch(f.Declared!.Attributes, @"\bPattern\s*=") => (Samples.Literal(words), null),
                _ => (Hole(f), null),
            };
        }

        private string Hole(Field f)
        {
            var method = $"{_name}{f.Member.Name}";
            if (!Holes.Any(h => h.StartsWith($"{_operation.Name}.{f.Member.Name}:", StringComparison.Ordinal)))
            {
                Holes.Add($"{_operation.Name}.{f.Member.Name}: {f.Type} is held to a pattern, which the test can't make text of. Fix: write {method} in {Relative(_app, TestFile)}, returning text its field takes.");
            }
            return $"{method}()";
        }

        private string Test(string tests)
        {
            var operation = _operation.Operation ?? _operation.Name;
            var url = Sample(Route, _route);
            var fields = Fields.ToList();
            var typed = fields.ToDictionary(f => f, Typed);
            var shown = fields.Where(f => !f.Hidden).ToList();
            var posted = string.Join(", ", fields.Select(f => $"new(\"{f.Name}\", {typed[f].Text})"));
            var sent = _filled.Where(f => f.From == "route")
                .Select(f => $"\"{f.Member.WireName}\":" + (f.Member.Type is "string" or "Guid" ? $"\"{GenerateLive.RouteSample(f.Member)}\"" : GenerateLive.RouteSample(f.Member)))
                .Concat(fields.Select(f => typed[f].Json is { } json ? $"\"{f.Wire}\":{json}" : $"\"{f.Wire}\":"))
                .Select(s => $"\n        Assert.Contains({Samples.Literal(s)}, input, StringComparison.Ordinal);");
            var kept = shown.Where(f => f.Kind is "text" or "integer" or "number" or "date" && !typed[f].Text.EndsWith("()", StringComparison.Ordinal))
                .Select(f => $"\n        Assert.Contains({Samples.Literal($"value=\"{Plain(typed[f].Text)}\"")}, form, StringComparison.Ordinal);");
            var keys = shown.Select(f => $"\n    [InlineData(\"{f.Wire}\", \"{FormId}-{GenerateLive.Kebab(f.Member.Name)}\")]").ToList();
            if (shown.Count > 0)
            {
                // As the platform names a member it couldn't read: the path its input was read at.
                keys.Add($"\n    [InlineData(\"$.{shown[0].Wire}\", \"{FormId}-{GenerateLive.Kebab(shown[0].Member.Name)}\")]");
            }
            var first = shown.FirstOrDefault();
            var refused = first is null ? "" : $$"""


                    [Fact]
                    public async Task A_refused_submit_answers_422_the_error_beside_its_field_and_what_was_typed_kept()
                    {
                        var (client, token) = await Opened();
                        _platform.Refuse("{{operation}}", Error.Validation(LeveeErrors.InvalidInput, "Not as sent.",
                            new Dictionary<string, IReadOnlyList<string>> { ["{{first.Wire}}"] = ["Not this one."] }));

                        using var response = await client.SendAsync(Post(token), Ct);
                        var form = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                        Assert.StartsWith("<form id=\"{{FormId}}\"", form.Trim(), StringComparison.Ordinal);
                        Assert.Contains("<p id=\"{{FormId}}-{{GenerateLive.Kebab(first.Member.Name)}}-error\" class=\"text-sm text-destructive\">Not this one.</p>", form, StringComparison.Ordinal);
                        // <levee-focus> moves to the first field marked so.
                        Assert.Contains("aria-invalid=\"true\" aria-describedby=\"{{FormId}}-{{GenerateLive.Kebab(first.Member.Name)}}-error\"", form, StringComparison.Ordinal);{{string.Concat(kept)}}
                        Assert.False(response.Headers.Contains("HX-Trigger"));
                    }

                    [Theory]{{string.Concat(keys)}}
                    public async Task Each_key_the_platform_refuses_a_member_by_marks_that_field(string key, string field)
                    {
                        var (client, token) = await Opened();
                        _platform.Refuse("{{operation}}", Error.Validation(LeveeErrors.InvalidInput, "Not as sent.",
                            new Dictionary<string, IReadOnlyList<string>> { [key] = ["Not this one."] }));

                        using var response = await client.SendAsync(Post(token), Ct);
                        var form = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                        Assert.Contains($"<p id=\"{field}-error\" class=\"text-sm text-destructive\">Not this one.</p>", form, StringComparison.Ordinal);
                        // Named by a field, the refusal isn't said again of the whole.
                        Assert.DoesNotContain("Not as sent.", form, StringComparison.Ordinal);
                    }
                """;
            var opened = _page is { Exists: false } ? _page.SamplePath : "/";
            var placed = _page is { Exists: false } ? $"\n        Assert.Contains(\"hx-post=\\\"{url}\\\"\", page, StringComparison.Ordinal);" : "";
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
                /// {{_name}}Form, through the web's own composition, against a platform stubbed on the wire: a valid submit sends
                /// {{operation}}, each field by the key the platform reads its member by, and raises '{{EventName}}'; a refused one
                /// answers 422, the error beside the field the platform named, what was typed kept.
                /// </summary>
                public sealed class {{_name}}FormTests : IAsyncDisposable
                {
                    // What {{operation}} answers.
                    {{GenerateLive.Fixture("Answered", Samples.Of(_operation.Generic("IOperation")!, 1))}}

                    private readonly StubPlatform _platform = new();
                    private readonly WebApplicationFactory<{{_web.Project}}.Entry> _web;

                    public {{_name}}FormTests() => _web = new WebApplicationFactory<{{_web.Project}}.Entry>().WithWebHostBuilder(web =>
                    {
                        web.UseEnvironment("Development");
                        web.UseSetting("{{Dev.PlatformSetting}}", "http://platform.test");
                        web.ConfigureTestServices(services => services.AddHttpClient(nameof(LeveeClient)).ConfigurePrimaryHttpMessageHandler(() => _platform));
                    });

                    public ValueTask DisposeAsync() => _web.DisposeAsync();

                    private static CancellationToken Ct => TestContext.Current.CancellationToken;

                    [Fact]
                    public async Task A_valid_submit_sends_the_operation_each_field_by_its_key_and_raises_its_event()
                    {
                        var (client, token) = await Opened();
                        _platform.Answer("{{operation}}", Answered);

                        using var response = await client.SendAsync(Post(token), Ct);
                        var form = await response.Content.ReadAsStringAsync(Ct);

                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        Assert.StartsWith("<form id=\"{{FormId}}\"", form.Trim(), StringComparison.Ordinal);
                        Assert.Equal(["{{operation}}"], _platform.Sent);
                        var input = _platform.Inputs["{{operation}}"];{{string.Concat(sent)}}
                        var raised = string.Join(",", response.Headers.GetValues("HX-Trigger"));
                        Assert.Contains("\"{{EventName}}\":", raised, StringComparison.Ordinal);
                        Assert.Contains("\"levee:toast\":", raised, StringComparison.Ordinal);
                    }{{refused}}

                    /// <summary>A page as its reader opened it{{(placed.Length > 0 ? ", the form on it" : "")}}, and its antiforgery token, which htmx sends on a post.</summary>
                    private async Task<(HttpClient Client, string Token)> Opened()
                    {
                        var client = _web.CreateClient();
                        var page = await client.GetStringAsync("{{opened}}", Ct);{{placed}}
                        _platform.Sent.Clear();
                        const string Meta = "name=\"levee-antiforgery\" content=\"";
                        var start = page.IndexOf(Meta, StringComparison.Ordinal) + Meta.Length;
                        return (client, page[start..page.IndexOf('"', start)]);
                    }

                    /// <summary>The form as its reader fills it in, each field by its name.</summary>
                    private static HttpRequestMessage Post(string token)
                    {
                        var request = new HttpRequestMessage(HttpMethod.Post, "{{url}}") { Content = new FormUrlEncodedContent([{{posted}}]) };
                        request.Headers.Add("HX-Request", "true");
                        request.Headers.Add("RequestVerificationToken", token);
                        return request;
                    }{{HoleMethods()}}{{Samples.Methods("    ")}}
                }

                """";
        }

        private string HoleMethods() => string.Concat(Fields.Where(f => Typed(f).Text.EndsWith("()", StringComparison.Ordinal)).Select(f => $$"""


                // {{_operation.Name}}.{{f.Member.Name}}: a {{f.Type}} held to a pattern. Return text its field takes, as a reader types it.
                private static string {{_name}}{{f.Member.Name}}() => throw new NotImplementedException("{{_operation.Name}}.{{f.Member.Name}} is a {{f.Type}} this test has no value of: write {{_name}}{{f.Member.Name}}, returning text its field takes.");
            """));

        /// <summary>A C# string literal's text: "1" is 1.</summary>
        private static string Plain(string literal) => literal.StartsWith("\"\"\"", StringComparison.Ordinal) ? literal[3..^3] : literal[1..^1];
    }

    private static string Said(IReadOnlyList<ContractTypes.Member> members) => members.Count == 0 ? "nothing" : string.Join(", ", members.Select(m => $"{m.Type} {m.Name}"));

    private static string Relative(WebApp app, string path) => Path.GetRelativePath(app.Root, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>What a new page's route carries of the operation's scope.</summary>
    private static readonly HashSet<string> Routable = new(StringComparer.Ordinal) { "string", "Guid", "int", "long" };

    /// <summary>What an event's detail carries as it is; an enum or a value object goes as its text.</summary>
    private static readonly HashSet<string> Scalars = new(StringComparer.Ordinal)
    {
        "string", "bool", "int", "long", "short", "byte", "sbyte", "uint", "ulong", "ushort", "decimal", "double", "float", "Guid", "DateOnly", "TimeOnly", "DateTimeOffset", "DateTime",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double",
        "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is",
        "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte",
        "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
        "ushort", "using", "virtual", "void", "volatile", "while",
    };

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex PascalName();

    [GeneratedRegex(@"^@page\s+""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex PageRoute();

    [GeneratedRegex(@"\[Parameter[^\]]*\]\s*public\s+(?<type>[\w.?<>]+)\s+(?<name>\w+)\s*\{")]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\{(\w+)(?::\w+)?\}")]
    private static partial Regex RouteValue();

    [GeneratedRegex(@"\[\s*ValueObject\s*\(\s*typeof\s*\(\s*(?:System\.)?(?:string|String)\s*\)")]
    private static partial Regex TextValue();

    [GeneratedRegex(@"Format\s*=\s*""([^""]*)""")]
    private static partial Regex FormatOf();
}
