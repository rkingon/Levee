using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

/// <summary>
/// The images beside a project's components, as Levee.Web's build lists them in obj (<see cref="Listing"/>): each image's
/// path in the project and its size. An image is every component's in its folder, named for its file
/// (<c>empty-state.png</c> is <c>EmptyState</c>).
/// </summary>
internal static class ComponentImages
{
    public const string Listing = "levee-images.txt";

    public sealed record Image(string Path, int Width, int Height)
    {
        public string Folder => RazorComponent.Folder(Path);

        public string File => Path.Substring(Path.LastIndexOf('/') + 1);

        public string? Member => MemberName(File);
    }

    public static bool IsListing(string path) => System.IO.Path.GetFileName(path) == Listing;

    public static IReadOnlyList<Image> Read(string text) =>
        text.Split('\n').Select(l => l.Trim('\r').Split('|'))
            .Where(p => p.Length == 3 && int.TryParse(p[1], out _) && int.TryParse(p[2], out _))
            .Select(p => new Image(p[0], int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();

    /// <summary>A file's member: its name's words, each capitalized (<c>empty-state.png</c>, <c>emptyState.png</c>: EmptyState); null where it has none.</summary>
    public static string? MemberName(string file)
    {
        var dot = file.LastIndexOf('.');
        var stem = dot > 0 ? file.Substring(0, dot) : file;
        var name = new StringBuilder();
        foreach (var word in Regex.Split(stem, @"[^\p{L}\p{Nd}]+").Where(w => w.Length > 0))
        {
            name.Append(char.ToUpperInvariant(word[0])).Append(word, 1, word.Length - 1);
        }
        if (name.Length == 0)
        {
            return null;
        }
        return char.IsDigit(name[0]) ? "_" + name : name.ToString();
    }

    /// <summary>
    /// Why an image beside <paramref name="component"/> gets no member, or null where it gets one: a name that isn't one,
    /// is the class's own (<c>Images</c>), or another image in its folder has; or a component that is itself named Images.
    /// </summary>
    public static string? Unnamed(Image image, IReadOnlyList<Image> folder, string component)
    {
        var member = image.Member;
        if (member is null)
        {
            return "its name has no letter or digit to make a member of";
        }
        if (member == "Images")
        {
            return "its member would be Images, the name of the class that holds it";
        }
        if (component == "Images")
        {
            return "the component it's beside is named Images, the name of the class that would hold it";
        }
        var twin = folder.FirstOrDefault(other => other != image && other.Member == member);
        return twin is null ? null : $"{twin.File}, beside it, makes the same member ({member})";
    }
}

/// <summary>
/// In a project that references Levee.Web: each component gets a member for each image in its folder,
/// <c>TicketCard.Images.EmptyState</c>, carrying its key (the assembly's name and its path) and its size, which
/// <c>&lt;Picture&gt;</c> renders. An image renamed or removed takes its member with it, so the build fails where it's used.
/// Each image's key is in the assembly's metadata too, so a web starting outside Development finds an image its build is
/// missing. What can't be a member is the analyzer's to say (LEVEE042).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentImageGenerator : IIncrementalGenerator
{
    private static readonly Regex Comments = new(@"@\*.*?\*@", RegexOptions.Singleline | RegexOptions.Compiled);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var web = context.CompilationProvider.Select((c, _) => (Levee: c.ReferencedAssemblyNames.Any(a => a.Name == "Levee.Web"), Assembly: c.AssemblyName ?? ""));
        var project = context.AnalyzerConfigOptionsProvider.Select((o, _) =>
        {
            o.GlobalOptions.TryGetValue("build_property.RootNamespace", out var root);
            if (!o.GlobalOptions.TryGetValue("build_property.ProjectDir", out var dir) || string.IsNullOrWhiteSpace(dir))
            {
                o.GlobalOptions.TryGetValue("build_property.MSBuildProjectDirectory", out dir);
            }
            return (Root: root?.Trim() ?? "", Dir: (dir?.Trim() ?? "").Replace('\\', '/').TrimEnd('/'));
        });
        var files = context.AdditionalTextsProvider
            .Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || ComponentImages.IsListing(f.Path))
            .Select((f, ct) => (Path: f.Path.Replace('\\', '/'), Text: f.GetText(ct)?.ToString() ?? ""))
            .Collect();
        context.RegisterSourceOutput(web.Combine(project).Combine(files), (spc, input) =>
        {
            var ((compilation, dir), all) = input;
            if (compilation.Levee)
            {
                Generate(spc, compilation.Assembly, dir.Root.Length > 0 ? dir.Root : compilation.Assembly, dir.Dir, all);
            }
        });
    }

    private static void Generate(SourceProductionContext context, string assembly, string root, string dir, ImmutableArray<(string Path, string Text)> files)
    {
        var listing = files.FirstOrDefault(f => ComponentImages.IsListing(f.Path));
        if (listing.Path is null)
        {
            return;
        }
        var images = ComponentImages.Read(listing.Text);
        if (images.Count == 0)
        {
            return;
        }
        var byFolder = images.GroupBy(i => i.Folder, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<ComponentImages.Image>)g.ToList(), StringComparer.Ordinal);
        var razor = files.Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)).ToList();
        var imports = razor.Where(f => Path.GetFileName(f.Path).Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => RazorComponent.Folder(f.Path), f => Comments.Replace(f.Text, ""), StringComparer.OrdinalIgnoreCase);
        var prefix = dir.Length == 0 ? "" : dir + "/";
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in razor.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            if (Path.GetFileName(file.Path).Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase) || !file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var folder = RazorComponent.Folder(file.Path.Substring(prefix.Length));
            if (!byFolder.TryGetValue(folder, out var beside))
            {
                continue;
            }
            var text = Comments.Replace(file.Text, "");
            var (ns, name, _) = RazorComponent.Name(file.Path, text, imports, root, dir);
            var members = beside.Where(i => ComponentImages.Unnamed(i, beside, name) is null).ToList();
            var full = ns.Length == 0 ? name : ns + "." + name;
            if (members.Count > 0 && written.Add(full))
            {
                context.AddSource($"{full}.Images.g.cs", Source(ns, name, RazorComponent.TypeParameters(text), members, assembly));
            }
        }
        var metadata = new StringBuilder().AppendLine("// <auto-generated/>");
        foreach (var image in images)
        {
            metadata.AppendLine($"[assembly: global::System.Reflection.AssemblyMetadata(\"Levee.Web.Image\", {Literal(Key(assembly, image))})]");
        }
        context.AddSource("LeveeComponentImages.g.cs", metadata.ToString());
    }

    private static string Key(string assembly, ComponentImages.Image image) => assembly + "/" + image.Path;

    private static string Source(string ns, string name, IReadOnlyList<string> typeParameters, List<ComponentImages.Image> images, string assembly)
    {
        var source = new StringBuilder().AppendLine("// <auto-generated/>").AppendLine("#nullable enable");
        var indent = "";
        if (ns.Length > 0)
        {
            source.AppendLine($"namespace {ns}").AppendLine("{");
            indent = "    ";
        }
        var generic = typeParameters.Count == 0 ? "" : "<" + string.Join(", ", typeParameters) + ">";
        source
            .AppendLine($"{indent}partial class {name}{generic}")
            .AppendLine($"{indent}{{")
            .AppendLine($"{indent}    /// <summary>The images beside this component, each built by the web's Vite: <c>&lt;Picture Image=\"@{name}.Images.{images[0].Member}\" Alt=\"...\" /&gt;</c> shows one.</summary>")
            .AppendLine($"{indent}    public static class Images")
            .AppendLine($"{indent}    {{");
        foreach (var image in images)
        {
            source
                .AppendLine($"{indent}        /// <summary><c>{Escaped(image.Path)}</c>, {image.Width} by {image.Height}.</summary>")
                .AppendLine($"{indent}        public static global::Levee.Web.ComponentImage {image.Member} {{ get; }} = global::Levee.Web.ComponentImage.FromBuild({Literal(Key(assembly, image))}, {image.Width}, {image.Height});");
        }
        source.AppendLine($"{indent}    }}").AppendLine($"{indent}}}");
        if (ns.Length > 0)
        {
            source.AppendLine("}");
        }
        return source.ToString();
    }

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    private static string Escaped(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
