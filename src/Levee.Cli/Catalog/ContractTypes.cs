using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// The types an app's Contracts project declares, read from its source as the generators write them (names, members,
/// bases), with those of the projects it references (a Kernel's typed ids and value objects).
/// </summary>
internal sealed partial class ContractTypes(IReadOnlyList<ContractTypes.Type> types)
{
    /// <param name="Defaulted">Whether a positional member has a default, so a caller may leave it out.</param>
    /// <param name="Wire">Its <c>[JsonPropertyName]</c>, when it's written under one.</param>
    internal sealed record Member(string Type, string Name, bool Defaulted = false, string? Wire = null)
    {
        public string WireName => Wire ?? JsonNamingPolicy.CamelCase.ConvertName(Name);
    }

    /// <summary>
    /// A declared type: its positional members (null when it has none in parentheses), every member (positional, then public
    /// properties), its bases, the [Operation] before it, an enum's members, its modifiers and the attributes before it.
    /// </summary>
    /// <param name="Unread">Why its [Operation] isn't read from its source (several, conditional, or declared twice): what it names isn't guessed.</param>
    internal sealed record Type(string Name, string Namespace, string Kind, IReadOnlyList<Member>? Positional, IReadOnlyList<Member> Members, string Bases,
        string Attribute, IReadOnlyList<string> Values, string Body, string Modifiers = "", string Attributes = "", string? Unread = null)
    {
        public string? FirstValue => Values.Count > 0 ? Values[0] : null;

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

        /// <summary>
        /// The operation's name, its [Operation]'s first argument where it's a literal without an escape, so its text is its
        /// value (an operation's name needs none); null where it's anything else (a constant).
        /// </summary>
        public string? Operation => Literal("first");

        /// <summary>
        /// The operation's name as the platform serves it, which a generated test stubs it by; refused, writing nothing, where
        /// its [Operation] isn't read here or names it otherwise than by a literal.
        /// </summary>
        public string Served => Operation ?? throw new CliException(Unread is { } why
            ? $"{Name}'s [Operation] isn't read from its source alone ({why}), so what the platform serves it as isn't guessed; nothing was written. "
                + $"Fix: write one [Operation(\"<your-area>.<your-verb>\", \"<your-access>\", ...)] of plain literals on {Name}, with nothing but attributes between it and {Name}."
            : $"{Name}'s [Operation] names it otherwise than by a literal, so what the platform serves it as "
                + $"can't be read here; nothing was written. Fix: name it with a literal on {Name}, [Operation(\"<your-area>.<your-verb>\", \"<your-access>\")].");

        /// <summary>What the caller needs, its [Operation]'s second positional argument where it's a literal without an escape.</summary>
        public string? Access => Literal("second");

        private string? Literal(string argument) =>
            Unread is null && Arguments().Match(Attribute) is { Success: true } m && m.Groups[argument] is { Success: true } literal
            && !literal.Value.Contains('\\', StringComparison.Ordinal) && !literal.Value.Contains('"', StringComparison.Ordinal) ? literal.Value : null;

        /// <summary>The member its scope key reads, for a record that's an IScopedOperation.</summary>
        public string? ScopeKey => Regex.Match(Body, @"ScopeKey\s*=>\s*(\w+)") is { Success: true } key ? key.Groups[1].Value : null;

        /// <summary>
        /// The positional member that carries the version its caller saw: the one <c>ExpectedVersion</c> reads, however it's
        /// implemented (<c>uint IVersionedOperation.ExpectedVersion =&gt; Seen;</c>, a getter returning it), or the member
        /// named <c>ExpectedVersion</c> (implementing it as it's declared, or by name on a record that isn't versioned).
        /// </summary>
        public Member? ExpectedVersion =>
            (VersionRead().Match(Body) is { Success: true } read ? Positional?.FirstOrDefault(m => m.Name == read.Groups[1].Value) : null)
            ?? Positional?.FirstOrDefault(m => m.Name == "ExpectedVersion");

        public bool Versioned => Regex.IsMatch(Bases, @"(?<!\w)IVersionedOperation\b");

        public bool Abstract => Modifiers.Contains("abstract", StringComparison.Ordinal);

    }

    public IReadOnlyList<Type> Types { get; } = types;

    public Type? Find(string name) => Types.FirstOrDefault(t => t.Name == name.TrimEnd('?').Split('.')[^1]);

    /// <summary>
    /// The <paramref name="generic"/> (an IOperation, an ISubscription) a command names: by its type's name, or by its
    /// operation's, as the catalog spells it (<c>notes.create</c>).
    /// </summary>
    public Type? Named(string name, string generic) => Types.FirstOrDefault(t => (t.Name == name || t.Operation == name) && t.Generic(generic) is not null);

    /// <summary>
    /// What <c>dotnet levee generate operation</c> is handed for an operation <paramref name="named"/> that isn't declared yet:
    /// one shaped as the catalog spells an operation (<c>notes.create</c>, lower case) is the operation's name, else the type's.
    /// </summary>
    public static string Undeclared(string named) => OperationName().IsMatch(named) ? $"{named} <YourType>" : $"<your-area>.<your-verb> {named}";

    /// <summary>The Contracts project's types, then those of every project it references, each read once.</summary>
    public static ContractTypes Read(string contracts)
    {
        var found = new List<Type>();
        var read = new HashSet<string>(StringComparer.Ordinal);
        var projects = new Queue<string>([Path.GetFullPath(contracts)]);
        while (projects.TryDequeue(out var project))
        {
            if (!read.Add(project) || !File.Exists(project))
            {
                continue;
            }
            found.AddRange(ReadProject(project));
            foreach (Match reference in ProjectReference().Matches(File.ReadAllText(project)))
            {
                projects.Enqueue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, reference.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar))));
            }
        }
        // A type declared twice (its parts, or one a symbol keeps out) has no one [Operation] its text alone settles.
        var twice = found.GroupBy(t => (t.Namespace, t.Name)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return new([.. found.Select(t => twice.Contains((t.Namespace, t.Name)) ? t with { Unread = t.Unread ?? Duplicated } : t)]);
    }

    private const string Directive = "its file has a preprocessor directive (a line beginning #), so which declarations build isn't knowable here";

    private const string Duplicated = "it's declared more than once, so which declaration's [Operation] holds isn't knowable here";

    private static List<Type> ReadProject(string project)
    {
        var dir = Path.GetDirectoryName(project)!;
        var found = new List<Type>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var path = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (path.StartsWith("bin/", StringComparison.Ordinal) || path.StartsWith("obj/", StringComparison.Ordinal))
            {
                continue;
            }
            var source = File.ReadAllText(file);
            var text = Code(source);
            var ns = FileNamespace().Match(text) is { Success: true } n ? n.Groups[1].Value : "";
            // Which declarations a directive keeps out isn't knowable from text, nor is telling one directive from another: in a file with any, no [Operation] is read.
            var directed = Directed(source);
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
                var attribute = OperationOpening().Matches(before).LastOrDefault() is { } opening ? before[opening.Index..] : "";
                // What's after the last statement before it: its attributes, never a using's or a namespace's text.
                var attributes = StatementEnd().Matches(before).LastOrDefault() is { } statement ? before[(statement.Index + statement.Length)..] : before;
                var properties = Property().Matches(body).Select(p => new Member(Regex.Replace(p.Groups["type"].Value, @"\s+", ""), p.Groups["name"].Value));
                IReadOnlyList<string> values = kind == "enum" ? [.. EnumMember().Matches(body).Select(e => e.Groups[1].Value)] : [];
                found.Add(new(declared.Groups["name"].Value, ns, kind, positional, [.. positional ?? [], .. kind == "enum" ? [] : properties], bases, attribute, values, body,
                    declared.Groups["mods"].Value, attributes, directed ? Directive : Unreadable(before)));
                from = end + 1;
            }
        }
        return found;
    }

    /// <summary>
    /// <paramref name="source"/> with every comment blanked to spaces, its line breaks kept: what the compiler reads, so a
    /// comment (an old <c>[Operation]</c>, a declaration commented out) is never read as code. A literal is kept as written,
    /// what looks like a comment inside it too.
    /// </summary>
    internal static string Code(string source)
    {
        var code = source.ToCharArray();
        var i = 0;
        while (i < code.Length)
        {
            var next = i + 1 < code.Length ? code[i + 1] : '\0';
            switch (code[i])
            {
                case '/' when next == '/':
                    // Ended by any of C#'s line terminators, a bare carriage return too, so the line after it is read.
                    for (; i < code.Length && code[i] is not ('\r' or '\n' or '\u0085' or '\u2028' or '\u2029'); i++)
                    {
                        code[i] = ' ';
                    }
                    break;
                case '/' when next == '*':
                    var closed = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    for (var end = closed < 0 ? code.Length : closed + 2; i < end; i++)
                    {
                        code[i] = code[i] is '\n' or '\r' ? code[i] : ' ';
                    }
                    break;
                case '"':
                    i = AfterString(source, i);
                    break;
                case '\'':
                    // A char literal: '"' would otherwise open a string.
                    i += i + 1 < code.Length && code[i + 1] == '\\' ? 3 : 2;
                    i = i < code.Length && code[i] == '\'' ? i + 1 : i;
                    break;
                default:
                    i++;
                    break;
            }
        }
        return new string(code);
    }

    /// <summary>
    /// Whether any line of <paramref name="code"/> begins, after whatever C# counts as whitespace, with <c>#</c>: a directive,
    /// or text inside a literal the reader takes for one. Never classified: any is enough.
    /// </summary>
    internal static bool Directed(string code) =>
        code.Split(['\r', '\n', '\u0085', '\u2028', '\u2029']).Any(line => line.TrimStart().StartsWith('#'));

    /// <summary>Where the string literal opening at <paramref name="at"/> ends: a raw one's, a verbatim one's or a regular one's.</summary>
    private static int AfterString(string source, int at)
    {
        var quotes = 0;
        while (at + quotes < source.Length && source[at + quotes] == '"')
        {
            quotes++;
        }
        if (quotes >= 3)
        {
            var fence = new string('"', quotes);
            var end = source.IndexOf(fence, at + quotes, StringComparison.Ordinal);
            return end < 0 ? source.Length : end + quotes;
        }
        var verbatim = at > 0 && (source[at - 1] == '@' || (source[at - 1] == '$' && at > 1 && source[at - 2] == '@'));
        for (var i = at + 1; i < source.Length; i++)
        {
            switch (source[i])
            {
                case '\\' when !verbatim:
                    i++;
                    break;
                case '"' when verbatim && i + 1 < source.Length && source[i + 1] == '"':
                    i++;
                    break;
                case '"':
                    return i + 1;
                case '\n' when !verbatim:
                    return i;
            }
        }
        return source.Length;
    }

    /// <summary>
    /// Why the [Operation] in <paramref name="before"/> (a declaration's source back to the one before it, its comments blanked)
    /// can't be told for the declaration's own from text alone; null where it can, or there's none. It's read only as one
    /// [Operation] of plain literals, followed by nothing but attribute lists: where it's one of several, or holds a string whose
    /// text a pattern can't bound, which attribute the compiler took isn't knowable here. A file's conditional blocks are its reader's.
    /// </summary>
    internal static string? Unreadable(string before)
    {
        var openings = OperationOpening().Matches(before);
        if (openings.Count == 0)
        {
            return null;
        }
        if (openings.Count > 1)
        {
            return "more than one [Operation] is written before it";
        }
        var opening = openings[0].Index;
        if (ListEnd(before, opening + 1) is not { } end)
        {
            return "its attribute list doesn't close";
        }
        if (Unbounded().IsMatch(before[opening..end]))
        {
            return "a raw or interpolated string, or a verbatim one with an escape, is in it";
        }
        return OnlyAttributes().IsMatch(before[(end + 1)..]) ? null : "something other than attributes is between it and the declaration";
    }

    /// <summary>Where the attribute list open at <paramref name="from"/> closes: its brackets counted, a plain literal's text skipped.</summary>
    private static int? ListEnd(string text, int from)
    {
        var depth = 1;
        for (var i = from; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"':
                    for (i++; i < text.Length && text[i] != '"'; i++)
                    {
                        i += text[i] == '\\' ? 1 : 0;
                    }
                    break;
                case '[':
                    depth++;
                    break;
                case ']' when --depth == 0:
                    return i;
            }
        }
        return null;
    }

    /// <summary>Whether a member's type is a list of something, shown joined.</summary>
    public static bool IsList(string type) => type.EndsWith("[]", StringComparison.Ordinal) || ListType().IsMatch(type);

    public static string SampleGuid(int n) => $"00000000-0000-0000-0000-{n:D12}";

    /// <summary>The members a record's parentheses declare: each one's type and name, its attributes and default aside.</summary>
    private static List<Member> Members(string text)
    {
        var members = new List<Member>();
        foreach (var part in Split(text))
        {
            var wire = JsonPropertyName().Match(part) is { Success: true } named ? named.Groups[1].Value : null;
            var unattributed = Regex.Replace(part, @"\[[^\]]+\]", "");
            var member = unattributed.Split('=')[0].Trim();
            var space = member.LastIndexOf(' ');
            if (space > 0)
            {
                members.Add(new(Regex.Replace(member[..space], @"\s+", ""), member[(space + 1)..], unattributed.Contains('=', StringComparison.Ordinal), wire));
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

    /// <summary>The type arguments of a generic, split at their commas outside brackets: string and int for Dictionary&lt;string,int&gt;.</summary>
    public static IReadOnlyList<string> Arguments(string type)
    {
        var open = type.IndexOf('<', StringComparison.Ordinal);
        return open < 0 || !type.EndsWith('>') ? [] : [.. Split(type[(open + 1)..^1]).Select(a => a.Trim())];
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

    // As the analyzers hold an operation's name.
    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationName();

    // [Operation( however C# lets it be written: qualified, with its suffix, spaced, or after another attribute in its list.
    [GeneratedRegex(@"[[,]\s*(?:global::)?(?:Levee\.)?Operation(?:Attribute)?\s*\(")]
    private static partial Regex OperationOpening();

    // A raw (""") or interpolated ($") string, or a verbatim one holding a backslash or a doubled quote: text a plain
    // literal's pattern doesn't bound. A verbatim one without either reads as the plain literal it equals.
    [GeneratedRegex(@"""""""|\$@?""|@\$""|@""[^""]*(?:\\|"""")")]
    private static partial Regex Unbounded();

    // Attribute lists alone, each of plain literals and no nested list.
    [GeneratedRegex(@"^\s*(?:\[(?:[^\[\]""]|""(?:[^""\\]|\\.)*"")*\]\s*)*$")]
    private static partial Regex OnlyAttributes();

    // An attribute's first two positional arguments, each a literal or not: a named argument (Summary = "...") is neither.
    [GeneratedRegex(@"^[[,]\s*(?:global::)?(?:Levee\.)?Operation(?:Attribute)?\s*\(\s*(?:@?""(?<first>(?:[^""\\]|\\.)*)""(?=\s*[,)])|[^,()=""]+(?=\s*[,)]))(?:\s*,\s*(?:@?""(?<second>(?:[^""\\]|\\.)*)""(?=\s*[,)])|[^,()=""]+(?=\s*[,)])))?")]
    private static partial Regex Arguments();

    [GeneratedRegex(@"\bExpectedVersion\s*(?:=>|\{\s*get\s*(?:=>|\{\s*return\b))\s*(?:this\s*\.\s*)?(\w+)")]
    private static partial Regex VersionRead();

    [GeneratedRegex(@"^namespace\s+([\w.]+)", RegexOptions.Multiline)]
    private static partial Regex FileNamespace();

    [GeneratedRegex(@"\bpublic\s+(?<mods>(?:(?:sealed|partial|readonly|abstract|static)\s+)*)(?<kind>record\s+struct|record\s+class|record|class|struct|enum)\s+(?<name>[A-Z]\w*)\b")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\bpublic\s+(?:required\s+)?(?<type>[\w.<>,?\[\] ]+?)\s+(?<name>[A-Z]\w*)\s*\{\s*get\b")]
    private static partial Regex Property();

    [GeneratedRegex(@"(?:^|,)\s*(?:\[[^\]]*\]\s*)*([A-Za-z_]\w*)", RegexOptions.Multiline)]
    private static partial Regex EnumMember();

    [GeneratedRegex(@"JsonPropertyName\(\s*""([^""]+)""\s*\)")]
    private static partial Regex JsonPropertyName();

    [GeneratedRegex(@"[;}][ \t]*\r?\n")]
    private static partial Regex StatementEnd();

    [GeneratedRegex(@"<ProjectReference\s+Include=""([^""]+\.csproj)""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"^(?:IReadOnlyList|IReadOnlyCollection|IEnumerable|IList|ICollection|List|ImmutableArray|ImmutableList|ISet|HashSet|IReadOnlySet|ImmutableHashSet|SortedSet)<")]
    private static partial Regex ListType();
}

/// <summary>
/// Sample values of contract types as the platform's wire writes them, for a generated test's fixtures: every member a
/// value (a nullable one too, a list one item), so the strict wire reads each back. A member it can't make a value of
/// (a value object held to a pattern, a type it can't see) is a hole: a method the test calls, which throws naming it until
/// it's written.
/// </summary>
internal sealed partial class Samples(ContractTypes contracts)
{
    /// <summary>A member the test's fixtures need a value of that this can't make: the method that gives it, and why.</summary>
    internal sealed record Hole(string Method, string Member, string Type, string Why);

    private const char Open = '\u0001';
    private const char Close = '\u0002';

    private readonly Dictionary<string, Hole> _holes = new(StringComparer.Ordinal);

    public IReadOnlyCollection<Hole> Holes => _holes.Values;

    /// <summary><paramref name="type"/>'s <paramref name="n"/>th sample, its top-level members as <paramref name="overrides"/> says by name.</summary>
    public string Of(ContractTypes.Type type, int n, IReadOnlyDictionary<string, string>? overrides = null) => Record(type, n, 0, overrides);

    /// <summary>A sample of a type as a member, a result or an item names it: <c>IReadOnlyList&lt;NoteView&gt;</c>, <c>uint</c>.</summary>
    public string Of(string type, int n) => Value(type, n, "Result", "Value", 0);

    /// <summary>A member's <paramref name="n"/>th sample, as <see cref="Of(ContractTypes.Type, int, IReadOnlyDictionary{string, string}?)"/> writes it.</summary>
    public string Of(ContractTypes.Type owner, ContractTypes.Member member, int n) => Value(member.Type, n, owner.Name, member.Name, 0);

    private string Record(ContractTypes.Type type, int n, int depth, IReadOnlyDictionary<string, string>? overrides = null)
    {
        var members = type.Members.Select(m =>
            $"\"{m.WireName}\":{(overrides is not null && overrides.TryGetValue(m.Name, out var given) ? given : Value(m.Type, n, type.Name, m.Name, depth))}");
        return "{" + string.Join(",", members) + "}";
    }

    private string Value(string type, int n, string owner, string member, int depth)
    {
        type = Regex.Replace(type, @"\s+", "");
        if (type.EndsWith('?'))
        {
            return Value(type[..^1], n, owner, member, depth);
        }
        if (type is "byte[]" or "Byte[]" or "System.Byte[]")
        {
            return $"\"{Convert.ToBase64String([(byte)n])}\"";
        }
        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            return $"[{Value(type[..^2], n, owner, member, depth + 1)}]";
        }
        if (ContractTypes.IsList(type))
        {
            return $"[{Value(ContractTypes.Arguments(type)[0], n, owner, member, depth + 1)}]";
        }
        if (Dictionary().IsMatch(type) && ContractTypes.Arguments(type) is [var key, var value])
        {
            return $"{{{Key(key, n, owner, member)}:{Value(value, n, owner, member, depth + 1)}}}";
        }
        if (Scalar(Primitive(type), n, member) is { } scalar)
        {
            return scalar;
        }
        var declared = contracts.Find(type);
        if (declared is null)
        {
            return HoleFor(owner, member, type, n, $"{type} isn't declared in Contracts or a project it references, so the test can't see what it's written as");
        }
        if (depth > 4)
        {
            return HoleFor(owner, member, type, n, $"{type} nests itself deeper than the test samples");
        }
        if (declared.Kind == "enum")
        {
            return declared.FirstValue is { } first
                ? $"\"{JsonNamingPolicy.CamelCase.ConvertName(first)}\""
                : HoleFor(owner, member, type, n, $"{type} has no member");
        }
        if (ValueObject().Match(declared.Attributes) is { Success: true } valueObject)
        {
            var wire = Primitive(valueObject.Groups["wire"].Value);
            var arguments = valueObject.Groups["args"].Value;
            if (Pattern().Match(arguments) is { Success: true } pattern)
            {
                return HoleFor(owner, member, type, n, $"{type} is written as a {wire} matching {pattern.Groups[1].Value}, which the test can't make one of");
            }
            var format = Format().Match(arguments) is { Success: true } f ? f.Groups[1].Value : null;
            return Formatted(wire, format, n, member) ?? Scalar(wire, n, member)
                ?? HoleFor(owner, member, type, n, $"{type} is written as a {wire}, which the test can't make one of");
        }
        if (declared.Abstract && Case().Match(declared.Attributes) is { Success: true } choice && contracts.Find(choice.Groups["case"].Value) is { } chosen)
        {
            var discriminator = choice.Groups["name"].Success ? JsonSerializer.Serialize(choice.Groups["name"].Value) : choice.Groups["number"].Value;
            var body = Record(chosen, n, depth + 1);
            return "{\"$type\":" + discriminator + (body.Length > 2 ? "," + body[1..] : "}");
        }
        if (declared.Kind.StartsWith("record", StringComparison.Ordinal) && !declared.Abstract)
        {
            return Record(declared, n, depth + 1);
        }
        return HoleFor(owner, member, type, n, $"{type} is a {(declared.Abstract ? "choice with no case it can find" : declared.Kind)}, which the test can't make one of");
    }

    /// <summary>A dictionary's key as JSON writes it: always a string.</summary>
    private string Key(string type, int n, string owner, string member)
    {
        var value = Value(type, n, owner, member, 0);
        return value.StartsWith('"') ? value : JsonSerializer.Serialize(value);
    }

    /// <summary>A value of the framework's as the wire writes it, by its keyword or its name; null for any other.</summary>
    private static string? Scalar(string type, int n, string member) => type switch
    {
        "string" => JsonSerializer.Serialize($"{member} {n}"),
        "char" => $"\"{(char)('a' + n - 1)}\"",
        "Guid" => $"\"{ContractTypes.SampleGuid(n)}\"",
        "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "Int128" or "UInt128" or "decimal" or "double" or "float" or "Half"
            => n.ToString(CultureInfo.InvariantCulture),
        "bool" => "true",
        "DateTimeOffset" => "\"2026-11-29T09:00:00+00:00\"",
        "DateTime" => "\"2026-11-29T09:00:00Z\"",
        "DateOnly" => "\"2026-11-29\"",
        "TimeOnly" => "\"09:00:00\"",
        "TimeSpan" => "\"00:05:00\"",
        "Uri" => $"\"https://example.com/{n}\"",
        "Version" => $"\"1.{n}\"",
        "Unit" => "{}",
        _ => null,
    };

    /// <summary>A value object's sample by the format its schema names, where its converter may check it.</summary>
    private static string? Formatted(string wire, string? format, int n, string member) => (wire, format) switch
    {
        ("string", "email") => $"\"{member.ToLowerInvariant()}{n}@example.com\"",
        ("string", "uri") => $"\"https://example.com/{n}\"",
        ("string", "uuid") => $"\"{ContractTypes.SampleGuid(n)}\"",
        ("string", "date") => "\"2026-11-29\"",
        ("string", "date-time") => "\"2026-11-29T09:00:00+00:00\"",
        _ => null,
    };

    /// <summary>A framework type's keyword: Int32 and System.UInt32 are int and uint.</summary>
    private static string Primitive(string type)
    {
        var name = type.StartsWith("System.", StringComparison.Ordinal) ? type[7..] : type;
        return name switch
        {
            "String" => "string",
            "Char" => "char",
            "Boolean" => "bool",
            "Byte" => "byte",
            "SByte" => "sbyte",
            "Int16" => "short",
            "UInt16" => "ushort",
            "Int32" => "int",
            "UInt32" => "uint",
            "Int64" => "long",
            "UInt64" => "ulong",
            "Decimal" => "decimal",
            "Double" => "double",
            "Single" => "float",
            _ => name,
        };
    }

    private string HoleFor(string owner, string member, string type, int n, string why)
    {
        var method = $"{owner}{member}";
        _holes.TryAdd(method, new(method, $"{owner}.{member}", type, why));
        return $"{Open}{method}:{n.ToString(CultureInfo.InvariantCulture)}{Close}";
    }

    /// <summary>
    /// JSON as a C# expression: one string literal, or literals and the calls to each hole's method joined, and whether
    /// it's a constant.
    /// </summary>
    public static (string Expression, bool Constant) CSharp(string json)
    {
        var parts = HoleMark().Split(json);
        var pieces = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i % 3 == 1)
            {
                pieces.Add($"{parts[i]}({parts[i + 1]})");
                i++;
            }
            else if (parts[i].Length > 0)
            {
                pieces.Add(Literal(parts[i]));
            }
        }
        return (pieces.Count == 0 ? "\"\"" : string.Join(" + ", pieces), parts.Length == 1);
    }

    /// <summary>Text as a literal: raw, as the platform writes it, where C# allows one; escaped otherwise.</summary>
    public static string Literal(string text) =>
        !text.StartsWith('"') && !text.EndsWith('"') && !text.Contains("\"\"\"", StringComparison.Ordinal) && !text.Contains('\n', StringComparison.Ordinal)
            ? $"\"\"\"{text}\"\"\""
            : "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";

    /// <summary>The methods a test declares for its holes, each throwing until it's written.</summary>
    public string Methods(string indent) => string.Concat(Holes.Select(h => $$"""


        {{indent}}// {{h.Member}}: {{h.Why}}. Return the {{h.Type}} the platform writes, as JSON, the nth of them told apart from the others.
        {{indent}}private static string {{h.Method}}(int n) => throw new NotImplementedException("{{h.Member}} is a {{h.Type}} this test has no value of: write {{h.Method}}, returning the JSON the platform writes for one.");
        """));

    [GeneratedRegex("\u0001(\\w+):(\\d+)\u0002")]
    private static partial Regex HoleMark();

    [GeneratedRegex(@"^(?:IReadOnlyDictionary|IDictionary|Dictionary|ImmutableDictionary|SortedDictionary)<")]
    private static partial Regex Dictionary();

    [GeneratedRegex(@"\[\s*ValueObject\s*\(\s*typeof\s*\(\s*(?<wire>[\w.]+)\s*\)(?<args>.*)")]
    private static partial Regex ValueObject();

    [GeneratedRegex(@"Pattern\s*=\s*@?""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"Format\s*=\s*""([^""]*)""")]
    private static partial Regex Format();

    [GeneratedRegex(@"\[\s*JsonDerivedType\s*\(\s*typeof\s*\(\s*(?<case>\w+)\s*\)\s*,\s*(?:""(?<name>[^""]*)""|(?<number>\d+))\s*\)\s*\]")]
    private static partial Regex Case();
}
