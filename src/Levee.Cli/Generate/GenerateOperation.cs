using System.Globalization;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee generate operation</c>: the contract in the Contracts project, a handler in Application that refuses
/// until it's written, and a test in the PipelineTest project holding the catalog to what was declared. Everything the generator
/// checks is asked for up front, so what's written builds. <c>--subscription</c> writes a subscription instead, its handler
/// the watch, read, follow shape.
/// </summary>
internal static partial class GenerateOperation
{
    public const string Command = "generate";

    public static void Write(Args args, string workingDirectory, TextWriter output)
    {
        var name = args.Positional(1, "the operation's name (notes.create)");
        var type = args.Positional(2, "the operation's type (CreateNote)");
        if (!OperationName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't an operation name: lowercase and dotted, like notes.create.");
        }
        if (!TypeName().IsMatch(type))
        {
            var last = type.Split('.')[^1];
            throw new CliException(type.Contains('.', StringComparison.Ordinal) && TypeName().IsMatch(last)
                ? $"'{type}' isn't a type name: the type's namespace comes from the operation name's prefix ({name} puts it in each project's {Area(name)} namespace), "
                    + $"so the type is named alone. Fix: dotnet levee generate operation {name} {last} ..., or start the operation's name with the area it belongs to."
                : $"'{type}' isn't a type name: one PascalCase name, like CreateNote.");
        }
        var access = args.Required("access", "what the caller needs, as the app's access policy names it");
        var summary = args.Required("summary", "what the operation does, for every projection and agent that lists it");
        var platform = args.Flag("platform");
        var unscoped = args.Flag("unscoped");
        var callerScoped = args.Flag("caller-scoped");
        var scopedBy = args.Option("scoped-by");
        var parentBy = args.Option("parent-by");
        if (new[] { platform, unscoped, callerScoped, scopedBy is not null, parentBy is not null }.Count(declared => declared) != 1)
        {
            throw new CliException("Say whose rows it sees, exactly one: --scoped-by <Property> (its input names the tenant, e.g. Tenant), --parent-by <Property> "
                + "(its input names the parent above the tenants, e.g. Organization), --caller-scoped (the caller's credentials carry it), --unscoped "
                + "(no tenant's rows: anyone's) or --platform (every tenant's rows: an operator's).");
        }
        var keyedBy = scopedBy ?? parentBy;
        if (keyedBy is not null && !TypeName().IsMatch(keyedBy))
        {
            throw new CliException($"'{keyedBy}' isn't a property name.");
        }
        var writes = args.Flag("writes");
        var subscription = args.Flag("subscription");
        if (subscription && parentBy is not null)
        {
            throw new CliException("A subscription opens no transaction for the database to hold to a parent (LEVEE124). Fix: --scoped-by the partition it "
                + "streams, and read the parent's rows with a --parent-by read the stream sends.");
        }
        if (subscription && writes)
        {
            throw new CliException("A subscription only reads: it streams what changes, and the operations that change it write. Fix: drop --writes, or generate the write as an operation of its own.");
        }
        var idempotency = args.Option("idempotency");
        if (writes && idempotency is null)
        {
            throw new CliException("An operation that writes says whether repeating it is safe: --idempotency idempotent|conflicts|none.");
        }
        if (!writes && idempotency is not null)
        {
            throw new CliException("--idempotency is for an operation that --writes; one that only reads is safe to repeat.");
        }
        var idempotencyMember = idempotency switch
        {
            null => null,
            "idempotent" => "Idempotent",
            "conflicts" => "Conflicts",
            "none" => "None",
            _ => throw new CliException($"--idempotency is idempotent, conflicts or none, not '{idempotency}'."),
        };
        var errors = (args.Option("errors") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (subscription && errors.Length > 0)
        {
            throw new CliException("A subscription declares no error codes of its handler's: it's refused as it opens, or ended on a recheck, by the access policy's and admissions' own codes. Fix: drop --errors.");
        }
        if (errors.FirstOrDefault(e => !OperationName().IsMatch(e)) is { } badCode)
        {
            throw new CliException($"'{badCode}' isn't an error code: lowercase and dotted, like notes.too_long.");
        }
        var result = args.Option("result")
            ?? (subscription ? throw new CliException("A subscription says what it streams, each item: --result NoteView.") : "Unit");
        var named = ResultNames(result)
            ?? throw new CliException($"'{result}' isn't a type: a name (NoteView), a scalar's keyword (int, string?), or a generic of them (IReadOnlyList<NoteView>).");
        if (subscription && named[0] is "IReadOnlyList" or "IReadOnlyCollection" or "IEnumerable" or "List")
        {
            throw new CliException($"A subscription streams its items one by one, so its result is the item, not {result}. Fix: --result {named[^1]}.");
        }

        var root = Files.AppRoot(workingDirectory);
        var contracts = Files.OneProjectOf(root, "Contracts");
        var application = Files.OneProjectOf(root, "Application");
        // A secondary pipeline project (a suite beside the app's own) isn't where an operation's pipeline test goes.
        var tests = Files.ProjectsOf(root, "PipelineTest").Where(t => !File.ReadAllText(t).Contains("<LeveeSecondaryTests>true</LeveeSecondaryTests>", StringComparison.Ordinal)).ToList();
        var area = Area(name);
        var contractsNamespace = $"{Files.RootNamespace(contracts)}.{area}";

        var metadata = new List<string> { $"Summary = {Literal(summary)}" };
        if (writes)
        {
            metadata.Add("Effects = Effects.Write");
            metadata.Add($"Idempotency = Idempotency.{idempotencyMember}");
        }
        if (platform)
        {
            metadata.Add("Platform = true");
        }
        if (parentBy is not null)
        {
            metadata.Add("Level = ScopeLevel.Parent");
        }
        if (unscoped)
        {
            metadata.Add("Unscoped = true");
        }
        if (callerScoped)
        {
            metadata.Add("CallerScoped = true");
        }
        if (errors.Length > 0)
        {
            metadata.Add($"Errors = [{string.Join(", ", errors.Select(Literal))}]");
        }
        var parameters = keyedBy is null ? "" : $"string {keyedBy}";
        var keyedAs = scopedBy is not null ? "IScopedOperation" : parentBy is not null ? "IParentScopedOperation" : null;
        var scopeKey = keyedBy is null ? ";" : $$"""

            {
                string {{keyedAs}}.{{(scopedBy is null ? "ParentKey" : "ScopeKey")}} => {{keyedBy}};
            }
            """;
        // A type another operation already declared (a view two operations answer with) is reused, not declared again; one
        // the BCL or Levee has is never the app's.
        var sources = Directory.EnumerateFiles(Path.GetDirectoryName(contracts)!, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();
        var own = TypeShape(result)!.Where(n => char.IsUpper(n.Name[0]) && !Known.Contains(n)).Distinct().ToList();
        var declaredIn = own.ToDictionary(n => n, n => sources.FirstOrDefault(text => Declares(text, n)));
        // What it declares is a record with no type parameters: a generic of the app's is the app's to declare, with its members.
        if (own.FirstOrDefault(n => n.Arity > 0 && declaredIn[n] is null) is ({ } generic, var arity))
        {
            var typeParameters = arity == 1 ? "T" : string.Join(", ", Enumerable.Range(1, arity).Select(i => $"T{i}"));
            throw new CliException($"--result {result} names {generic} with {arity} type argument{(arity == 1 ? "" : "s")}, which the Contracts project doesn't declare, "
                + $"and the generator declares a record with none. Fix: declare it in the Contracts project first, public sealed record {generic}<{typeParameters}>(<YourMembers>);, "
                + $"or answer a type of the operation's own, --result {generic}View.");
        }
        if (Keyword(name, area, contractsNamespace, type, [.. own.Where(n => declaredIn[n] is null).Select(n => n.Name)]) is { } keyword)
        {
            throw new CliException(keyword);
        }
        // Declared in another area: the files that name it need that area's namespace.
        var resultNamespaces = declaredIn.Values.OfType<string>()
            .Select(text => Regex.Match(text, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline))
            .Where(m => m.Success).Select(m => m.Groups[1].Value)
            .Where(ns => ns != contractsNamespace).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var resultDeclaration = string.Concat(own.Where(n => declaredIn[n] is null).Select(n => $"""

            public sealed record {n.Name}();

            """));

        var handler = subscription ? $$"""
            using System.Runtime.CompilerServices;
            using Levee;
            using {{contractsNamespace}};

            namespace {{Files.RootNamespace(application)}}.{{area}};

            internal sealed class {{type}}Handler(IChangeSignals signals) : ISubscriptionHandler<{{type}}, {{result}}>
            {
                public async IAsyncEnumerable<{{result}}> SubscribeAsync({{type}} subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
                {
                    // Watch first, then read, then follow: what commits between the read and the first signal isn't missed.
                    var changes = await signals.WatchAsync({{Literal(name.Split('.')[0] + ".changed")}}, ct);
                    foreach (var item in await ReadAsync(subscription, null, context, ct))
                    {
                        yield return item;
                    }
                    await foreach (var change in changes.WithCancellation(ct))
                    {
                        foreach (var item in await ReadAsync(subscription, change.Key, context, ct))
                        {
                            yield return item;
                        }
                    }
                }

                // A signal is a reason to read, never the data: take a Dispatcher and send the operation that reads what changed
                // (key), or everything (no key), as the subscription's caller: dispatcher.SendAsync(read, context.Principal, ct).
                // A read that fails ends the stream rather than leave its reader following nothing.
                private static Task<IReadOnlyList<{{result}}>> ReadAsync({{type}} subscription, string? key, SubscriptionContext context, CancellationToken ct) =>
                    throw new NotImplementedException({{Literal($"{name} isn't implemented yet.")}});
            }

            """ : $$"""
            using Levee;
            using {{contractsNamespace}};

            namespace {{Files.RootNamespace(application)}}.{{area}};

            internal sealed class {{type}}Handler : IOperationHandler<{{type}}, {{result}}>
            {
                public Task<Result<{{result}}>> HandleAsync({{type}} operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<{{result}}>>(Error.Unavailable(LeveeErrors.NotImplemented, {{Literal($"{name} isn't implemented yet.")}}));
            }

            """;
        var files = new Dictionary<string, string>
        {
            [Path.Combine(Path.GetDirectoryName(contracts)!, area, $"{type}.cs")] = $$"""
                using Levee;

                namespace {{contractsNamespace}};
                {{resultDeclaration}}
                [Operation({{Literal(name)}}, {{Literal(access)}}, {{string.Join(", ", metadata)}})]
                public sealed record {{type}}({{parameters}}) : {{(subscription ? "ISubscription" : "IOperation")}}<{{result}}>{{(keyedAs is null ? "" : $", {keyedAs}")}}{{scopeKey}}

                """,
            [Path.Combine(Path.GetDirectoryName(application)!, area, $"{type}Handler.cs")] = handler,
        };
        if (tests.Count == 1)
        {
            var testsNamespace = $"{Files.RootNamespace(tests[0])}.{area}";
            var catalogTest = $$"""
                    [Fact]
                    public void Is_in_the_catalog_as_declared()
                    {
                        var operation = LeveeComposition.Catalog.Find({{Literal(name)}});

                        Assert.NotNull(operation);
                        Assert.Equal(({{Literal(access)}}, Effects.{{(writes ? "Write" : "Read")}}, {{Bool(platform)}}, {{Bool(unscoped)}}, {{Bool(callerScoped)}}), (operation.Access, operation.Effects, operation.Platform, operation.Unscoped, operation.CallerScoped));{{(parentBy is null ? "" : """

                            Assert.Equal(ScopeLevel.Parent, operation.Level);
                    """)}}
                    }
                """;
            var fixture = Path.Combine(Path.GetDirectoryName(tests[0])!, "PipelineFixture.cs");
            files[Path.Combine(Path.GetDirectoryName(tests[0])!, area, $"{type}Tests.cs")] = File.Exists(fixture)
                ? PipelineTests(testsNamespace, contractsNamespace, type, name, keyedBy, subscription, errors, catalogTest, Collected(File.ReadAllText(fixture)))
                : $$"""
                using Levee;
                using Levee.Generated;

                namespace {{testsNamespace}};

                public sealed class {{type}}Tests
                {
                {{catalogTest}}
                }

                """;
        }
        if (resultNamespaces.Count > 0)
        {
            var usings = string.Concat(resultNamespaces.Select(ns => $"using {ns};\n"));
            files = files.ToDictionary(f => f.Key, f => f.Value.Replace("using Levee;\n", $"using Levee;\n{usings}", StringComparison.Ordinal));
        }
        Files.WriteNew(files, output);
        if (subscription && Files.ProjectsOf(root, "Web").Count > 0 && WebApp.Of(root, "where its Contracts project is") is var app && app.Webs().Count > 0)
        {
            output.WriteLine($"""

                Next, once its handler reads what it streams:
                  {GenerateLive.Hint(app, app.Webs().Count > 1 ? "<Web>" : null, type)}
                """);
        }
    }

    /// <summary>A fixture shared by its collection, not the run: the scaffold's before 0.15.0.</summary>
    private static bool Collected(string fixture) =>
        fixture.Contains("ICollectionFixture<PipelineFixture>", StringComparison.Ordinal) && !fixture.Contains("AssemblyFixture(typeof(PipelineFixture))", StringComparison.Ordinal);

    /// <summary>
    /// The operation's tests on the pipeline fixture: sent through the dispatcher (a subscription opened and read once), and
    /// each declared code asserted on its send, so the build holds them (LEVEE127); each red until its arguments, its caller
    /// and the kind each code is failed with are written.
    /// </summary>
    /// <param name="collected">The fixture is a collection's (an app made before its fixture was the run's), which a class joins by name.</param>
    private static string PipelineTests(string testsNamespace, string contractsNamespace, string type, string name, string? keyedBy, bool subscription, string[] errors, string catalogTest,
        bool collected)
    {
        var arguments = keyedBy is null ? "" : $"Unwritten<string>(\"the {keyedBy} it's sent in\")";
        var send = subscription ? "SubscribeAsync" : "SendAsync";
        var principal = "Unwritten<Principal>(\"a caller its access policy admits\")";
        var sent = subscription
            ? $$"""
                    [Fact]
                    public async Task Is_opened_through_the_pipeline_and_streams()
                    {
                        var opened = await Dispatcher.SubscribeAsync(new {{type}}({{arguments}}), {{principal}}, Ct);

                        Assert.True(opened.IsSuccess, opened.Error?.Message);
                        // Its first item, read under a deadline: an open stream that never answers fails, not hangs.
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                        deadline.CancelAfter(TimeSpan.FromSeconds(10));
                        await using var items = opened.Value.GetAsyncEnumerator(deadline.Token);
                        Assert.True(await items.MoveNextAsync());
                    }
                """
            : $$"""
                    [Fact]
                    public async Task Is_sent_through_the_pipeline()
                    {
                        var result = await Dispatcher.SendAsync(new {{type}}({{arguments}}), {{principal}}, Ct);

                        Assert.True(result.IsSuccess, result.Error?.Message);
                    }
                """;
        // Named for its code, numbered where two codes read alike (orders.closed, orders_closed).
        var named = errors.Select(code => "Fails_" + string.Concat(code.Split('.', '_').Where(w => w.Length > 0).Select(w => char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]))).ToList();
        var failures = string.Concat(errors.Select((code, i) => $$"""

                    [Fact]
                    public async Task {{named[i] + (named.Take(i).Contains(named[i]) ? $"_{i + 1}" : "")}}()
                    {
                        var result = await Dispatcher.{{send}}(new {{type}}({{arguments}}), {{principal}}, Ct);

                        Outcomes.Failed(result, Unwritten<ErrorKind>({{Literal($"the kind {code} is failed with")}}), {{Literal(code)}});
                    }

                """));
        return $$"""
            using Levee;
            using Levee.Generated;{{(errors.Length > 0 ? "\nusing Levee.Testing;" : "")}}
            using Microsoft.Extensions.DependencyInjection;
            using {{contractsNamespace}};

            namespace {{testsNamespace}};

            /// <summary>{{name}} sent through the Host's own pipeline: red until what each test sends, as whom, is written.</summary>{{(collected ? "\n[Collection(PipelineFixture.Name)]" : "")}}
            public sealed class {{type}}Tests(PipelineFixture pipeline)
            {
                private static CancellationToken Ct => TestContext.Current.CancellationToken;

                private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

            {{catalogTest}}

            {{sent}}
            {{failures}}
                private static T Unwritten<T>(string what) => throw new InvalidOperationException($"Write {what}.");
            }

            """;
    }

    /// <summary>The name's first segment as a folder and namespace: <c>user_profiles.create</c> is UserProfiles.</summary>
    private static string Area(string name) =>
        string.Concat(name.Split('.')[0].Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]));

    /// <summary>
    /// Why a name it would write is a language's keyword, which the scaffold's analyzers refuse as a public name (CA1716): the
    /// area's namespace, the operation's type, a result type it declares. Null when none is.
    /// </summary>
    private static string? Keyword(string name, string area, string contractsNamespace, string type, IReadOnlyList<string> results)
    {
        if (Keywords.Contains(area))
        {
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            return $"'{name}' would put it in the namespace {contractsNamespace}, and {area} is a keyword (Visual Basic's), which the build refuses as "
                + $"a namespace (CA1716). Fix: name it for the area it's about, <your_area>.{name[(dot + 1)..]}.";
        }
        if (Keywords.Contains(type))
        {
            return $"{type} is a keyword (Visual Basic's), which the build refuses as a type's name (CA1716). Fix: name the operation for what it does, <YourOperation>.";
        }
        return results.FirstOrDefault(Keywords.Contains) is { } result
            ? $"--result {result} is a keyword (Visual Basic's), which the build refuses as a type's name (CA1716). Fix: name it for what it holds, --result {result}View."
            : null;
    }

    /// <summary>
    /// Visual Basic's keywords as CA1716 lists them (without those it omits, as FxCop did), compared without case, as Visual Basic
    /// does. C#'s are lowercase, and every name the generator writes is PascalCase, so none of theirs can match.
    /// </summary>
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AddHandler", "AddressOf", "Alias", "And", "AndAlso", "As", "Boolean", "ByRef", "Byte", "ByVal", "Call", "Case", "Catch",
        "CBool", "CByte", "CChar", "CDate", "CDbl", "CDec", "Char", "CInt", "Class", "CLng", "CObj", "Const", "Continue", "CSByte",
        "CShort", "CSng", "CStr", "CType", "CUInt", "CULng", "CUShort", "Date", "Decimal", "Declare", "Default", "Delegate", "Dim",
        "DirectCast", "Do", "Double", "Each", "Else", "ElseIf", "End", "Enum", "Erase", "Error", "Event", "Exit", "False",
        "Finally", "For", "Friend", "Function", "Get", "GetType", "Global", "GoTo", "Handles", "If",
        "Implements", "Imports", "In", "Inherits", "Integer", "Interface", "Is", "IsNot", "Lib", "Like", "Long", "Loop", "Me",
        "Mod", "Module", "MustInherit", "MustOverride", "MyBase", "MyClass", "Namespace", "Narrowing", "New", "Next", "Not",
        "Nothing", "NotInheritable", "NotOverridable", "Object", "Of", "On", "Operator", "Option", "Optional", "Or", "OrElse",
        "Overloads", "Overridable", "Overrides", "ParamArray", "Partial", "Private", "Property", "Protected", "Public", "RaiseEvent",
        "ReadOnly", "ReDim", "REM", "RemoveHandler", "Resume", "Return", "SByte", "Select", "Set", "Shadows", "Shared", "Short",
        "Single", "Static", "Step", "Stop", "String", "Structure", "Sub", "SyncLock", "Then", "Throw", "To", "True", "Try", "TryCast",
        "TypeOf", "UInteger", "ULong", "UShort", "Using", "When", "While", "Widening", "With", "WithEvents",
        "WriteOnly", "Xor",
    };

    private static string Literal(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// The BCL's and Levee's types a result may name, which the app never declares, by name and arity, as C# tells them apart:
    /// every file it writes opens with <c>using Levee;</c>, so a record of the app's named as one of Levee's (<c>SignInAs</c>)
    /// would be ambiguous wherever both are, while one named as a generic of Levee's (<c>FeedPage</c>, beside
    /// <c>FeedPage&lt;T&gt;</c>) is the app's to declare.
    /// </summary>
    private static readonly HashSet<(string Name, int Arity)> Known =
    [
        .. new[]
        {
            typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Uri),
            typeof(Nullable<>), typeof(KeyValuePair<,>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(IReadOnlyDictionary<,>),
            typeof(IReadOnlySet<>), typeof(IEnumerable<>), typeof(IList<>), typeof(ICollection<>), typeof(List<>), typeof(IDictionary<,>),
            typeof(Dictionary<,>), typeof(ISet<>), typeof(HashSet<>), typeof(System.Collections.Immutable.ImmutableArray<>),
            typeof(System.Collections.Immutable.ImmutableList<>),
        }
        .Concat(typeof(Unit).Assembly.GetExportedTypes().Where(t => t.Namespace == nameof(Levee) && !t.IsNested))
        .Select(t => (t.Name.Split('`')[0], t.IsGenericTypeDefinition ? t.GetGenericArguments().Length : 0)),
    ];

    /// <summary>Whether <paramref name="source"/> declares a type of <paramref name="shape"/>'s name with its arity, as C# tells two of one name apart.</summary>
    private static bool Declares(string source, (string Name, int Arity) shape) =>
        Regex.Matches(source, $@"\b(?:record|class|struct|interface|enum)\s+{Regex.Escape(shape.Name)}\b\s*(<[^<>]*>)?")
            .Any(m => (m.Groups[1].Success ? m.Groups[1].Value.Count(c => c == ',') + 1 : 0) == shape.Arity);

    /// <summary>The contract language's scalars C# names by a keyword (<c>int</c>, <c>string</c>): the only lowercase names a result holds.</summary>
    private static readonly HashSet<string> Keyworded = new(ContractLanguage.ScalarNames.Values.Where(n => char.IsLower(n[0])), StringComparer.Ordinal);

    /// <summary>
    /// The names <c>--result</c> is made of (<see cref="TypeNames"/>), or null when one is neither PascalCase nor a scalar's
    /// keyword: what it would write as a type of the app's, or leave undeclared, wouldn't compile.
    /// </summary>
    internal static IReadOnlyList<string>? ResultNames(string type) =>
        TypeNames(type) is { } names && names.All(n => char.IsUpper(n[0]) || Keyworded.Contains(n)) ? names : null;

    /// <summary>
    /// The names a type is made of, outermost first (<c>IReadOnlyList&lt;NoteView&gt;</c> is IReadOnlyList and NoteView), or
    /// null when it isn't a name or a generic of names, each nullable at most once; a scalar's keyword takes no arguments.
    /// </summary>
    internal static IReadOnlyList<string>? TypeNames(string type) => TypeShape(type)?.Select(n => n.Name).ToList();

    /// <summary>The names <see cref="TypeNames"/> reads, each with the number of type arguments it's given there.</summary>
    private static List<(string Name, int Arity)>? TypeShape(string type)
    {
        // Spaces only beside a bracket or a comma: between two names they're no type.
        type = Regex.Replace(type.Trim(), @"\s*([<>,?])\s*", "$1");
        var names = new List<(string Name, int Arity)>();
        var open = new Stack<int>();
        var expectName = true;
        var afterName = false;
        var nullable = false;
        foreach (Match token in TypeToken().Matches(type))
        {
            var text = token.Value;
            switch (text)
            {
                case "<" when afterName && !Keyworded.Contains(names[^1].Name):
                    open.Push(names.Count - 1);
                    names[^1] = (names[^1].Name, 1);
                    expectName = true;
                    break;
                case "," when !expectName && open.Count > 0:
                    names[open.Peek()] = (names[open.Peek()].Name, names[open.Peek()].Arity + 1);
                    expectName = true;
                    nullable = false;
                    break;
                case ">" when !expectName && open.Count > 0:
                    open.Pop();
                    nullable = false;
                    break;
                case "?" when !expectName && !nullable:
                    nullable = true;
                    break;
                default:
                    if (!expectName || !char.IsLetter(text[0]))
                    {
                        return null;
                    }
                    names.Add((text, 0));
                    expectName = false;
                    afterName = true;
                    continue;
            }
            afterName = false;
        }
        var whole = string.Concat(TypeToken().Matches(type).Select(m => m.Value));
        return names.Count > 0 && open.Count == 0 && !expectName && whole == type ? names : null;
    }

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*|[<>,?]")]
    private static partial Regex TypeToken();

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial Regex OperationName();

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex TypeName();

    private static string Bool(bool value) => value ? "true" : "false";
}
