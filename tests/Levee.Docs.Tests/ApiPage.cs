using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Levee.Docs.Tests;

/// <summary>
/// The API reference: each package's public API as its <c>PublicAPI.*.txt</c> declares it (what the build holds a change of
/// to a deliberate diff), each type and member with the summary its XML docs ship with, so the page is what the packages
/// are and an agent reads signatures here instead of in the source.
/// </summary>
internal static partial class ReferencePages
{
    /// <summary>The packages an app writes against, in the order a reader meets them.</summary>
    private static readonly string[] ApiPackages =
        ["Levee", "Levee.EntityFrameworkCore", "Levee.ApiAccess", "Levee.Invitations", "Levee.Webhooks", "Levee.AspNetCore", "Levee.ApiAccess.Host", "Levee.Identity", "Levee.Identity.Host", "Levee.Oxbow", "Levee.Events", "Levee.Inbound", "Levee.Inbound.Host", "Levee.S3", "Levee.Plans", "Levee.Http", "Levee.Client", "Levee.Mcp", "Levee.Testing", "Levee.Web"];

    public static string Api()
    {
        var text = new StringBuilder($"""
            # API

            {Marker("each package's PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt, with the summaries of its XML docs")}

            Every public type and member of each package, as the package declares it: the signature as its `PublicAPI.*.txt`
            tracks it (`!` a reference that's never null, `?` one that may be), and its summary. A record's own members
            (equality, `Deconstruct`, `<Clone>$`, `ToString`) are left out. The guides say what to write; this is what's
            there to write it with.

            """);
        foreach (var package in ApiPackages)
        {
            var docs = XmlDocs.Load(Path.Combine(AppContext.BaseDirectory, $"{package}.xml"));
            text.Append(CultureInfo.InvariantCulture, $"\n## {package}\n");
            foreach (var type in ApiLines(package).GroupBy(l => l.Container, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var declared = type.FirstOrDefault(l => l.IsType);
                text.Append(CultureInfo.InvariantCulture, $"\n**`{declared?.Display ?? type.Key}`**");
                var summary = docs.Summary("T", type.Key, null);
                if (summary is not null)
                {
                    text.Append(CultureInfo.InvariantCulture, $": {summary}");
                }
                text.Append('\n');
                var members = type.Where(l => !l.IsType && !l.Boilerplate).ToList();
                if (members.Count > 0)
                {
                    text.Append('\n');
                }
                foreach (var member in Accessors(members))
                {
                    text.Append(CultureInfo.InvariantCulture, $"- `{member.Display}`");
                    // A primary constructor's docs are its type's, said once above.
                    if (docs.Summary(member.Kind, member.Container, member) is { } said && said != summary)
                    {
                        text.Append(CultureInfo.InvariantCulture, $": {said}");
                    }
                    text.Append('\n');
                }
            }
        }
        return text.ToString();
    }

    private static IEnumerable<ApiLine> ApiLines(string package)
    {
        const string Removed = "*REMOVED*";
        var lines = new[] { "PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt" }.SelectMany(f => File.ReadAllLines(Repo.Path("src", package, f))).ToList();
        // A shipped member an unshipped change removes (a default dropped, a signature changed) is no longer what an app writes against.
        var removed = lines.Where(l => l.StartsWith(Removed, StringComparison.Ordinal)).Select(l => l[Removed.Length..]).ToHashSet(StringComparer.Ordinal);
        return lines.Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith(Removed, StringComparison.Ordinal) && !removed.Contains(l))
            .Distinct(StringComparer.Ordinal)
            .Select(ApiLine.Parse);
    }

    /// <summary>A property's accessors as one line: its name, what it holds, and get, set or init.</summary>
    private static IEnumerable<ApiLine> Accessors(List<ApiLine> members)
    {
        foreach (var group in members.GroupBy(m => m.Accessor is null ? m.Raw : m.Container + "." + m.Name, StringComparer.Ordinal)
            .OrderBy(g => g.First().Name, StringComparer.Ordinal).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = group.First();
            if (first.Accessor is null)
            {
                yield return first;
                continue;
            }
            var get = group.FirstOrDefault(m => m.Accessor == "get");
            var accessors = string.Join(" ", group.Select(m => m.Accessor).Order(StringComparer.Ordinal).Select(a => a + ";"));
            yield return first with { Display = $"{first.Modifiers}{first.Name} {{ {accessors} }}{(get is null ? "" : $" -> {get.Returns}")}" };
        }
    }

    /// <summary>One line of a <c>PublicAPI.*.txt</c>: what it declares, where, and how it's shown.</summary>
    private sealed record ApiLine(string Raw, string Container, string Name, string Kind, bool IsType, string? Accessor, IReadOnlyList<string> Parameters,
        string? Returns, string Modifiers, string Display)
    {
        private static readonly string[] Prefixes = ["static ", "abstract ", "virtual ", "override ", "const ", "readonly ", "sealed "];

        private static readonly HashSet<string> RecordMembers = new(StringComparer.Ordinal)
        {
            "<Clone>$", "Deconstruct", "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "operator ==", "operator !=",
        };

        /// <summary>What a record writes of itself, which a reader never calls by name.</summary>
        public bool Boilerplate => RecordMembers.Contains(Name) && (Modifiers.Contains("override", StringComparison.Ordinal) || Name is "<Clone>$" or "Deconstruct"
            || Name.StartsWith("operator", StringComparison.Ordinal) || Parameters.Count == 1 && Name == "Equals");

        public static ApiLine Parse(string raw)
        {
            var rest = raw;
            var modifiers = "";
            for (var again = true; again;)
            {
                again = false;
                foreach (var prefix in Prefixes.Where(p => rest.StartsWith(p, StringComparison.Ordinal)))
                {
                    modifiers += prefix;
                    rest = rest[prefix.Length..];
                    again = true;
                }
            }
            var declared = rest;
            string? returns = null;
            if (rest.IndexOf(" -> ", StringComparison.Ordinal) is var arrow and >= 0)
            {
                returns = rest[(arrow + 4)..];
                rest = rest[..arrow];
            }
            // A constant's or an enum member's value; a parameter's default is inside its parentheses.
            if (TopLevel(rest, '(') < 0 && rest.IndexOf(" = ", StringComparison.Ordinal) is var equals and >= 0)
            {
                rest = rest[..equals];
            }
            var open = TopLevel(rest, '(');
            var path = open < 0 ? rest : rest[..open];
            IReadOnlyList<string> parameters = open < 0 ? [] : ParameterTypes(rest[(open + 1)..rest.LastIndexOf(')')]);
            if (returns is null && open < 0)
            {
                // A type's own line: its name, generic parameters and all.
                return new(raw, Bare(path), path, "T", true, null, [], null, modifiers, $"{modifiers}{path}");
            }
            var operatorAt = new[] { ".operator ", ".implicit operator ", ".explicit operator " }
                .Select(o => path.IndexOf(o, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            var dot = operatorAt >= 0 ? operatorAt : LastTopLevelDot(path);
            var shown = $"{modifiers}{declared[(dot + 1)..]}";
            var (container, name) = (path[..dot], path[(dot + 1)..]);
            string? accessor = null;
            if (open < 0 && name is "get" or "set" or "init")
            {
                accessor = name;
                var ownerDot = LastTopLevelDot(container);
                (container, name) = (container[..ownerDot], container[(ownerDot + 1)..]);
            }
            var kind = accessor is not null ? "P" : open >= 0 ? "M" : "F";
            return new(raw, Bare(container), name, kind, false, accessor, parameters, returns, modifiers, shown);
        }

        /// <summary>A type's name without its generic parameters, as its doc id has it before the arity.</summary>
        public static string Bare(string type)
        {
            // Each generic type's parameters as its doc id writes them, by count: IOperation<TResult> is IOperation`1, never IOperation.
            var named = new StringBuilder();
            for (var i = 0; i < type.Length; i++)
            {
                if (type[i] != '<')
                {
                    named.Append(type[i]);
                    continue;
                }
                var (depth, count) = (0, 1);
                for (; i < type.Length; i++)
                {
                    depth += type[i] == '<' ? 1 : type[i] == '>' ? -1 : 0;
                    count += depth == 1 && type[i] == ',' ? 1 : 0;
                    if (depth == 0)
                    {
                        break;
                    }
                }
                named.Append(CultureInfo.InvariantCulture, $"`{count}");
            }
            return named.ToString();
        }

        private static int TopLevel(string text, char c)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                depth += text[i] == '<' ? 1 : text[i] == '>' ? -1 : 0;
                if (depth == 0 && text[i] == c)
                {
                    return i;
                }
            }
            return -1;
        }

        private static int LastTopLevelDot(string text)
        {
            var depth = 0;
            for (var i = text.Length - 1; i >= 0; i--)
            {
                depth += text[i] == '>' ? 1 : text[i] == '<' ? -1 : 0;
                if (depth == 0 && text[i] == '.')
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>Each parameter's type, by the last part of its name, as a doc id's type reads once its namespace is gone.</summary>
        private static List<string> ParameterTypes(string list)
        {
            var found = new List<string>();
            var (depth, start) = (0, 0);
            for (var i = 0; i <= list.Length; i++)
            {
                if (i == list.Length || (list[i] == ',' && depth == 0))
                {
                    var one = list[start..i].Trim();
                    if (one.Length > 0)
                    {
                        found.Add(Simple(one));
                    }
                    start = i + 1;
                    continue;
                }
                depth += list[i] is '<' or '(' ? 1 : list[i] is '>' or ')' ? -1 : 0;
            }
            return found;
        }

        private static string Simple(string parameter)
        {
            foreach (var word in new[] { "this ", "params ", "out ", "ref ", "in ", "scoped " })
            {
                if (parameter.StartsWith(word, StringComparison.Ordinal))
                {
                    parameter = parameter[word.Length..];
                }
            }
            var type = parameter.Contains(' ', StringComparison.Ordinal) && TopLevel(parameter, ' ') is var space and > 0 ? parameter[..space] : parameter;
            type = GenericArgs().Replace(type.Replace("!", "", StringComparison.Ordinal), "");
            var nullable = type.EndsWith('?') && !type.EndsWith("[]?", StringComparison.Ordinal);
            type = type.TrimEnd('?');
            var array = type.EndsWith("[]", StringComparison.Ordinal);
            type = type.TrimEnd('[', ']', '?');
            type = type[(type.LastIndexOf('.') + 1)..];
            type = Keywords.TryGetValue(type, out var named) ? named : type;
            return (nullable && Keywords.ContainsValue(type) ? "Nullable" : type) + (array ? "[]" : "");
        }
    }

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["string"] = "String", ["int"] = "Int32", ["long"] = "Int64", ["bool"] = "Boolean", ["object"] = "Object", ["decimal"] = "Decimal",
        ["double"] = "Double", ["float"] = "Single", ["byte"] = "Byte", ["char"] = "Char", ["uint"] = "UInt32", ["ulong"] = "UInt64",
        ["short"] = "Int16", ["ushort"] = "UInt16", ["sbyte"] = "SByte",
    };

    [GeneratedRegex("<[^<>]*(<[^<>]*>[^<>]*)*>")]
    private static partial Regex GenericArgs();

    /// <summary>A package's XML docs, each member's summary by its doc id's kind, container, name and parameters.</summary>
    private sealed partial class XmlDocs
    {
        private readonly List<(string Kind, string Container, string Name, List<string> Parameters, string Summary)> _members = [];

        // A record's parameters, documented on the record: what its properties are.
        private readonly Dictionary<(string Type, string Name), string> _parameters = [];

        public static XmlDocs Load(string path)
        {
            var docs = new XmlDocs();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"{Path.GetFileName(path)} isn't beside the tests: its package ships no XML docs (GenerateDocumentationFile).", path);
            }
            foreach (var element in XDocument.Load(path).Descendants("member"))
            {
                var id = element.Attribute("name")!.Value;
                if (id.StartsWith("T:", StringComparison.Ordinal))
                {
                    foreach (var parameter in element.Elements("param"))
                    {
                        if (parameter.Attribute("name")?.Value is { } named && Text(parameter) is { Length: > 0 } means)
                        {
                            docs._parameters[(id[2..], named)] = means;
                        }
                    }
                }
                if (element.Element("summary") is not { } summary || Text(summary) is not { Length: > 0 } said)
                {
                    continue;
                }
                var kind = id[..1];
                var body = id[2..];
                var open = body.IndexOf('(', StringComparison.Ordinal);
                var member = MethodArity().Replace(open < 0 ? body : body[..open], "");
                var parameters = open < 0 ? [] : DocParameters(body[(open + 1)..^1]);
                if (kind == "T")
                {
                    docs._members.Add((kind, member, "", [], said));
                    continue;
                }
                var dot = member.LastIndexOf('.');
                var name = member[(dot + 1)..];
                var container = member[..dot];
                name = name == "#ctor" ? container[(container.LastIndexOf('.') + 1)..] : name;
                docs._members.Add((kind, container, name, parameters, said));
            }
            return docs;
        }

        public string? Summary(string kind, string container, ApiLine? member)
        {
            if (member is null)
            {
                return _members.FirstOrDefault(m => m.Kind == "T" && m.Container == container).Summary;
            }
            var named = _members.Where(m => m.Container == container && m.Name == (member.Name == "this[]" ? "Item" : member.Name)
                && (m.Kind == kind || (kind == "F" && m.Kind is "F" or "P" or "E"))).ToList();
            if (kind != "M")
            {
                return named.FirstOrDefault().Summary
                    ?? (kind == "P" && _parameters.TryGetValue((container, member.Name), out var parameter) ? parameter : null);
            }
            var counted = named.Where(m => m.Parameters.Count == member.Parameters.Count).ToList();
            return (counted.FirstOrDefault(m => m.Parameters.SequenceEqual(member.Parameters, StringComparer.Ordinal)) is { Summary: not null } exact
                ? exact : counted.FirstOrDefault()).Summary;
        }

        private static List<string> DocParameters(string list)
        {
            var found = new List<string>();
            var (depth, start) = (0, 0);
            for (var i = 0; i <= list.Length; i++)
            {
                if (i == list.Length || (list[i] == ',' && depth == 0))
                {
                    var one = list[start..i].Replace("@", "", StringComparison.Ordinal);
                    var array = one.EndsWith("[]", StringComparison.Ordinal);
                    one = Braces().Replace(one, "").TrimEnd('[', ']');
                    one = Arity().Replace(one, "");
                    found.Add(one[(one.LastIndexOf('.') + 1)..] + (array ? "[]" : ""));
                    start = i + 1;
                    continue;
                }
                depth += list[i] is '{' or '(' ? 1 : list[i] is '}' or ')' ? -1 : 0;
            }
            return found;
        }

        /// <summary>A summary as one line of markdown: a reference by its name, code as code.</summary>
        private static string Text(XElement summary)
        {
            var text = new StringBuilder();
            foreach (var node in summary.Nodes())
            {
                text.Append(node switch
                {
                    XText t => t.Value,
                    XElement { Name.LocalName: "see" or "seealso" } e when e.Attribute("cref") is { } cref => $"`{Named(cref.Value)}`",
                    XElement { Name.LocalName: "see" } e when e.Attribute("langword") is { } word => $"`{word.Value}`",
                    XElement { Name.LocalName: "paramref" or "typeparamref" } e => $"`{e.Attribute("name")?.Value}`",
                    XElement { Name.LocalName: "c" } e => $"`{e.Value}`",
                    XElement e => e.Value,
                    _ => "",
                });
            }
            return Whitespace().Replace(text.ToString(), " ").Trim();
        }

        private static string Named(string cref)
        {
            var body = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
            var open = body.IndexOf('(', StringComparison.Ordinal);
            body = Arity().Replace(open < 0 ? body : body[..open], "");
            var parts = body.Split('.');
            return parts.Length > 1 && cref.StartsWith("T:", StringComparison.Ordinal) is false ? $"{parts[^2]}.{parts[^1]}" : parts[^1];
        }

        [GeneratedRegex("`+\\d+")]
        private static partial Regex Arity();

        // A generic method's type parameters, ``1: its name is the method's alone, as the API's line names it.
        [GeneratedRegex("``\\d+")]
        private static partial Regex MethodArity();

        [GeneratedRegex("\\{[^{}]*(\\{[^{}]*\\}[^{}]*)*\\}")]
        private static partial Regex Braces();

        [GeneratedRegex("\\s+")]
        private static partial Regex Whitespace();
    }
}
