using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

/// <summary>
/// A .razor file's component as Razor names it, for a generator that adds to it: a source generator can't see what Razor
/// generates, so its namespace is read as Razor makes it, from its own <c>@namespace</c>, else the nearest
/// <c>_Imports.razor</c>'s with the folders below it, else the root namespace and its folders.
/// </summary>
internal static class RazorComponent
{
    private static readonly Regex Namespace = new(@"^[ \t]*@namespace\s+(?<ns>[\w.]+)", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex TypeParameter = new(@"^[ \t]*@typeparam\s+(?<name>[A-Za-z_]\w*)", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>
    /// Its namespace and name, and the text of each <c>_Imports.razor</c> from the project's root down to its folder.
    /// <paramref name="imports"/> is each _Imports' text by its folder, comments removed; <paramref name="text"/> the file's.
    /// </summary>
    public static (string Namespace, string Name, IReadOnlyList<string> Imports) Name(string path, string text, IReadOnlyDictionary<string, string> imports,
        string root, string project)
    {
        var directory = Folder(path);
        var relative = project.Length > 0 && directory.StartsWith(project, StringComparison.OrdinalIgnoreCase)
            ? directory.Substring(project.Length).Trim('/')
            : "";
        var chain = new List<string>();
        var folders = relative.Length == 0 ? [] : relative.Split('/');
        for (var depth = 0; depth <= folders.Length; depth++)
        {
            if (imports.TryGetValue(At(project, folders, depth), out var import))
            {
                chain.Add(import);
            }
        }
        string? ns = Namespace.Match(text) is { Success: true } own ? own.Groups["ns"].Value : null;
        for (var depth = folders.Length; ns is null && depth >= 0; depth--)
        {
            if (imports.TryGetValue(At(project, folders, depth), out var import) && Namespace.Match(import) is { Success: true } declared)
            {
                ns = string.Join(".", new[] { declared.Groups["ns"].Value }.Concat(folders.Skip(depth).Select(Sanitized)));
            }
        }
        ns ??= string.Join(".", root.Split('.').Where(p => p.Length > 0).Select(Sanitized).Concat(folders.Select(Sanitized)));
        return (ns, Sanitized(Path.GetFileNameWithoutExtension(path)), chain);
    }

    /// <summary>Its type parameters' names, as its <c>@typeparam</c> lines declare them.</summary>
    public static IReadOnlyList<string> TypeParameters(string text) =>
        TypeParameter.Matches(text).Cast<Match>().Select(m => m.Groups["name"].Value).ToList();

    /// <summary>A path's folder, without its trailing slash; paths are normalized to '/'.</summary>
    public static string Folder(string path) => path.Substring(0, Math.Max(0, path.LastIndexOf('/')));

    private static string At(string project, string[] folders, int depth) =>
        depth == 0 ? project : project + "/" + string.Join("/", folders.Take(depth));

    /// <summary>What Razor makes a name out of a file's or a folder's: every character no identifier takes becomes <c>_</c>.</summary>
    public static string Sanitized(string name)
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
}
