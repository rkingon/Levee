using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Analyzers;

/// <summary>
/// In a project that references Levee.Web: each component marked [Fragment] gets its URL, a static <c>For</c> taking its
/// route's values, typed as the [Parameter]s they bind (<c>ProductList.For(string team)</c>). A source generator can't see
/// what Razor generates, so a .razor file is read as the analyzers get it: its <c>@attribute [Fragment(...)]</c>, its
/// <c>@code</c> block's [Parameter]s and the usings they're typed under, its namespace as Razor makes it; a code-behind's
/// are read from its symbols. What's wrong (a parameter missing, a type no route carries) is the analyzer's to say, over
/// the whole compilation: where this can't write a URL, it writes none.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class FragmentGenerator : IIncrementalGenerator
{
    private const string LeveeWeb = "Levee.Web";
    private const string FragmentAttribute = "Levee.Web.FragmentAttribute";
    private const string ParameterAttribute = "Microsoft.AspNetCore.Components.ParameterAttribute";

    /// <summary>What Razor puts in scope of every component, before its _Imports and its own usings.</summary>
    private static readonly string[] RazorUsings = ["System", "System.Collections.Generic", "System.Linq", "System.Threading.Tasks", "Microsoft.AspNetCore.Components"];

    private static readonly Regex Comments = new(@"@\*.*?\*@", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Marked = new(
        @"^[ \t]*@attribute\s+\[\s*(?:global::)?(?:Levee\.Web\.)?Fragment(?:Attribute)?\s*\(\s*(?:route\s*:\s*)?""(?<route>[^""\\]*)""(?<rest>[^\]]*)\)\s*\]",
        RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Post = new(@"\bMethod\s*=\s*(?:global::)?(?:Levee\.Web\.)?FragmentMethod\s*\.\s*Post\b", RegexOptions.Compiled);
    private static readonly Regex Namespace = new(@"^[ \t]*@namespace\s+(?<ns>[\w.]+)", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Using = new(@"^[ \t]*@using\s+(?!\()(?<using>[^\r\n;]+?)\s*;?[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex TypeParameter = new(@"^[ \t]*@typeparam\b", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Property = new(
        @"(?<attributes>(?:\[[^\[\]]*\]\s*)+)public\s+(?:(?:required|virtual|override|new|sealed)\s+)*(?<type>[A-Za-z_][\w.:]*(?:\s*<[^;{}()=]*?>)?(?:\[\])*\??)\s+(?<name>[A-Za-z_]\w*)\s*\{\s*get\b",
        RegexOptions.Compiled);
    private static readonly Regex Parameter = new(@"(?<![\w.])(?:Microsoft\.AspNetCore\.Components\.)?Parameter(?:Attribute)?\b(?!\w)", RegexOptions.Compiled);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var web = context.CompilationProvider.Select((c, _) => (Levee: c.ReferencedAssemblyNames.Any(a => a.Name == LeveeWeb), Assembly: c.AssemblyName ?? ""));
        var project = context.AnalyzerConfigOptionsProvider.Select((o, _) =>
        {
            o.GlobalOptions.TryGetValue("build_property.RootNamespace", out var root);
            if (!o.GlobalOptions.TryGetValue("build_property.ProjectDir", out var dir) || string.IsNullOrWhiteSpace(dir))
            {
                o.GlobalOptions.TryGetValue("build_property.MSBuildProjectDirectory", out dir);
            }
            return (Root: root?.Trim() ?? "", Dir: Normalized(dir?.Trim() ?? "").TrimEnd('/'));
        });
        var razor = context.AdditionalTextsProvider
            .Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            .Select((f, ct) => new RazorFile(Normalized(f.Path), f.GetText(ct)?.ToString() ?? ""))
            .Collect();
        var behind = context.SyntaxProvider.CreateSyntaxProvider(
                (node, _) => node is ClassDeclarationSyntax c && c.Modifiers.Any(SyntaxKind.PartialKeyword),
                (syntax, ct) => CodeBehind.Of((INamedTypeSymbol?)syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, ct)))
            .Where(c => c is not null)
            .Select((c, _) => c!)
            .Collect();
        context.RegisterSourceOutput(web.Combine(project).Combine(razor).Combine(behind), (spc, input) =>
        {
            var (((compilation, dir), files), partials) = input;
            if (compilation.Levee)
            {
                Generate(spc, compilation.Assembly, dir.Root, dir.Dir, files, partials);
            }
        });
    }

    private static void Generate(SourceProductionContext context, string assembly, string root, string dir, ImmutableArray<RazorFile> files,
        ImmutableArray<CodeBehind> partials)
    {
        var imports = files.Where(f => Path.GetFileName(f.Path).Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Directory(f.Path), f => Comments.Replace(f.Text, ""), StringComparer.OrdinalIgnoreCase);
        var components = files.Where(f => !Path.GetFileName(f.Path).Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase))
            .Select(f => Component.Read(f, imports, root.Length > 0 ? root : assembly, dir))
            .GroupBy(c => c.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var behinds = partials.GroupBy(p => p.FullName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Aggregate((a, b) => a.With(b)), StringComparer.Ordinal);
        foreach (var name in components.Keys.Concat(behinds.Keys).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal))
        {
            components.TryGetValue(name, out var markup);
            behinds.TryGetValue(name, out var code);
            var fragment = code?.Fragment ?? markup?.Fragment;
            if (fragment is null || markup is null && code is null || (markup?.Generic ?? false) || (code?.Generic ?? false))
            {
                continue;
            }
            var (parameters, problem) = FragmentRoute.Read(fragment.Value.Route);
            if (problem is not null)
            {
                continue;
            }
            var typed = new List<(string Name, string Type)>();
            foreach (var parameter in parameters)
            {
                var type = code?.Parameters.FirstOrDefault(p => string.Equals(p.Name, parameter, StringComparison.OrdinalIgnoreCase)).Type
                    ?? markup?.Parameters.FirstOrDefault(p => string.Equals(p.Name, parameter, StringComparison.OrdinalIgnoreCase)).Type;
                if (type is null)
                {
                    break;
                }
                typed.Add((parameter, type));
            }
            if (typed.Count == parameters.Count)
            {
                context.AddSource($"{name}.Fragment.g.cs", Source(name, fragment.Value, typed, markup?.Usings ?? []));
            }
        }
    }

    private static string Source(string fullName, (string Route, bool Post) fragment, IReadOnlyList<(string Name, string Type)> parameters, IReadOnlyList<string> usings)
    {
        var dot = fullName.LastIndexOf('.');
        var ns = dot < 0 ? null : fullName.Substring(0, dot);
        var type = fullName.Substring(dot + 1);
        var method = fragment.Post ? "Post" : "Get";
        var arguments = string.Join(", ", parameters.Select(p => $"{p.Type} {Identifier(p.Name)}"));
        var values = string.Concat(parameters.Select(p => ", " + Identifier(p.Name)));
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable");
        var indent = "";
        if (ns is not null)
        {
            source.AppendLine($"namespace {ns}").AppendLine("{");
            indent = "    ";
        }
        // The usings the component's own [Parameter]s are typed under, inside its namespace as Razor puts them.
        foreach (var directive in usings)
        {
            source.AppendLine($"{indent}using {directive};");
        }
        source
            .AppendLine($"{indent}partial class {type}")
            .AppendLine($"{indent}{{")
            .AppendLine($"{indent}    /// <summary>This fragment's URL, {method.ToUpperInvariant()} <c>{Escaped(fragment.Route)}</c>, filled with its route's values: what <c>HxRegion</c>, <c>HxForm</c> and <c>HxButton</c> take.</summary>")
            .AppendLine($"{indent}    public static global::Levee.Web.FragmentUrl For({arguments}) =>")
            .AppendLine($"{indent}        global::Levee.Web.FragmentUrl.FromRoute(typeof({type}), {SymbolDisplay.FormatLiteral(fragment.Route, quote: true)}, global::Levee.Web.FragmentMethod.{method}{values});")
            .AppendLine($"{indent}}}");
        if (ns is not null)
        {
            source.AppendLine("}");
        }
        return source.ToString();
    }

    private static string Identifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static string Escaped(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Normalized(string path) => path.Replace('\\', '/');

    private static string Directory(string path) => path.Substring(0, Math.Max(0, path.LastIndexOf('/')));

    /// <summary>What Razor makes a name out of a file's or a folder's: every character no identifier takes becomes <c>_</c>.</summary>
    private static string Sanitized(string name)
    {
        var builder = new StringBuilder(name.Length + 1);
        foreach (var c in name)
        {
            builder.Append(SyntaxFacts.IsIdentifierPartCharacter(c) ? c : '_');
        }
        if (builder.Length == 0 || !SyntaxFacts.IsIdentifierStartCharacter(builder[0]))
        {
            builder.Insert(0, '_');
        }
        return builder.ToString();
    }

    private sealed record RazorFile(string Path, string Text);

    /// <summary>A .razor component as its markup says: its full name, as Razor makes it, its fragment and its own [Parameter]s.</summary>
    private sealed record Component(string FullName, (string Route, bool Post)? Fragment, bool Generic, IReadOnlyList<(string Name, string Type)> Parameters,
        IReadOnlyList<string> Usings)
    {
        public static Component Read(RazorFile file, Dictionary<string, string> imports, string root, string project)
        {
            var text = Comments.Replace(file.Text, "");
            var directory = Directory(file.Path);
            var relative = project.Length > 0 && directory.StartsWith(project, StringComparison.OrdinalIgnoreCase)
                ? directory.Substring(project.Length).Trim('/')
                : "";
            // _Imports apply from the project's root down to the file's own folder, the nearest @namespace with the folders below it.
            var chain = new List<string>();
            var folders = relative.Length == 0 ? [] : relative.Split('/');
            for (var depth = 0; depth <= folders.Length; depth++)
            {
                var at = depth == 0 ? project : project + "/" + string.Join("/", folders.Take(depth));
                if (imports.TryGetValue(at, out var import))
                {
                    chain.Add(import);
                }
            }
            string? ns = Namespace.Match(text) is { Success: true } own ? own.Groups["ns"].Value : null;
            for (var depth = folders.Length; ns is null && depth >= 0; depth--)
            {
                var at = depth == 0 ? project : project + "/" + string.Join("/", folders.Take(depth));
                if (imports.TryGetValue(at, out var import) && Namespace.Match(import) is { Success: true } declared)
                {
                    ns = string.Join(".", new[] { declared.Groups["ns"].Value }.Concat(folders.Skip(depth).Select(Sanitized)));
                }
            }
            ns ??= string.Join(".", new[] { root }.Concat(folders.Select(Sanitized)).Where(p => p.Length > 0));
            var name = Sanitized(Path.GetFileNameWithoutExtension(file.Path));
            var usings = RazorUsings.Concat(chain.Concat([text]).SelectMany(t => Using.Matches(t).Cast<Match>().Select(m => m.Groups["using"].Value.Trim())))
                .Distinct(StringComparer.Ordinal).ToList();
            (string, bool)? fragment = Marked.Match(text) is { Success: true } marked
                ? (marked.Groups["route"].Value, Post.IsMatch(marked.Groups["rest"].Value))
                : null;
            var parameters = Property.Matches(text).Cast<Match>()
                .Where(m => Parameter.IsMatch(m.Groups["attributes"].Value))
                .Select(m => (m.Groups["name"].Value, Regex.Replace(m.Groups["type"].Value, @"\s+", " ")))
                .ToList();
            return new Component(ns.Length == 0 ? name : ns + "." + name, fragment, TypeParameter.IsMatch(text), parameters, usings);
        }
    }

    /// <summary>A component's C# partial (its code-behind): its [Parameter]s with their types as the compiler sees them, and a [Fragment] there.</summary>
    private sealed record CodeBehind(string FullName, (string Route, bool Post)? Fragment, bool Generic, IReadOnlyList<(string Name, string Type)> Parameters)
    {
        private static readonly SymbolDisplayFormat Qualified =
            SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        public static CodeBehind? Of(INamedTypeSymbol? type)
        {
            if (type is null)
            {
                return null;
            }
            var fragment = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == FragmentAttribute);
            var parameters = type.GetMembers().OfType<IPropertySymbol>()
                .Where(p => p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ParameterAttribute))
                .Select(p => (p.Name, p.Type.ToDisplayString(Qualified)))
                .ToList();
            if (fragment is null && parameters.Count == 0)
            {
                return null;
            }
            (string, bool)? marked = fragment is { ConstructorArguments.Length: 1 } && fragment.ConstructorArguments[0].Value is string route
                ? (route, fragment.NamedArguments.Any(a => a.Key == "Method" && a.Value.Value is 1))
                : null;
            return new CodeBehind(type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithGenericsOptions(SymbolDisplayGenericsOptions.None)),
                marked, type.TypeParameters.Length > 0, parameters);
        }

        public CodeBehind With(CodeBehind other) =>
            new(FullName, Fragment ?? other.Fragment, Generic || other.Generic, [.. Parameters, .. other.Parameters]);
    }
}
