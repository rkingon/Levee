using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Levee.Analyzers;

/// <summary>
/// A project that references Levee.Web is held to its stack. LEVEE025: pages render on the server, statically (no interactive
/// render mode, no Blazor script, no streamed render, no Razor Pages or MVC views). LEVEE026: no scoped CSS, which Tailwind never sees. LEVEE027:
/// a tag with the web's elements' prefix has its element file, and an element file is shown by some markup. LEVEE035: no
/// htmx request, target, trigger or swap written by hand, in markup or in a string, but the few that are the markup's own
/// (<see cref="Htmx"/>); Levee.Web's components write the rest. LEVEE179: a region rendered with its page given content
/// (<see cref="RenderedRegions"/>). Levee.Web's Vite
/// plugin holds the scripts themselves; this reads the markup Razor gives the analyzers and the files Levee.Web's targets add:
/// a web's element files and those of the shared Web projects it references, and, in a shared project, the markup of the
/// app's webs beside it (<see cref="WebsMarkup"/>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WebAnalyzer : DiagnosticAnalyzer
{
    private const string PrefixProperty = "build_property.LeveeElementPrefix";

    private const string ProjectDirProperty = "build_property.ProjectDir";

    /// <summary>
    /// What Levee.Web's targets write in a shared Web project's obj: the markup of the app's webs beside it, which may show its
    /// elements. A copy, since a .razor file given to a project's analyzers is compiled by its Razor generator too.
    /// </summary>
    internal const string WebsMarkup = "levee-webs.markup";

    /// <summary>The page-wide elements Levee.Web's runtime has (ui/runtime/elements): a layout shows them, no web writes them.</summary>
    internal static readonly ImmutableArray<string> LeveeTags = ImmutableArray.Create("levee-failure", "levee-focus", "levee-toasts");

    /// <summary>Hyphenated names SVG and MathML have, which are no custom element's.</summary>
    private static readonly ImmutableHashSet<string> Reserved = ImmutableHashSet.Create(
        "annotation-xml", "color-profile", "font-face", "font-face-src", "font-face-uri", "font-face-format", "font-face-name", "missing-glyph");

    private static readonly ImmutableHashSet<string> InteractiveSetup = ImmutableHashSet.Create(
        "AddInteractiveServerComponents", "AddInteractiveWebAssemblyComponents", "AddInteractiveServerRenderMode", "AddInteractiveWebAssemblyRenderMode",
        "AddServerSideBlazor", "MapBlazorHub");

    private static readonly ImmutableHashSet<string> Views = ImmutableHashSet.Create(
        "AddRazorPages", "MapRazorPages", "AddControllersWithViews", "AddMvc", "MapControllerRoute", "MapDefaultControllerRoute", "MapAreaControllerRoute");

    private static readonly ImmutableHashSet<string> InteractiveModes = ImmutableHashSet.Create(
        "InteractiveServerRenderMode", "InteractiveWebAssemblyRenderMode", "InteractiveAutoRenderMode");

    private static readonly Regex Comments = new(@"@\*.*?\*@|<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex RenderMode = new(@"@rendermode\b", RegexOptions.Compiled);
    private static readonly Regex BlazorScript = new(@"blazor\.(web|server|webassembly)\.js", RegexOptions.Compiled);
    private static readonly Regex StreamRendering = new(@"@attribute\s*\[[^\]]*?\bStreamRendering(?:Attribute)?\b(?!\s*\(\s*false\s*\))", RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"<([a-z][a-z0-9]*(?:-[a-z0-9]+)+)(?=[\s/>])", RegexOptions.Compiled);
    private static readonly Regex Img = new(@"<img\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Src = new(@"\ssrc\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Alt = new(@"\salt\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PictureOpens = new(@"<picture\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PictureCloses = new(@"</picture\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.WebInteractive, Descriptors.WebStreamRendering, Descriptors.WebViews, Descriptors.WebScopedCss, Descriptors.WebTagWithoutElement, Descriptors.WebElementUnused,
            Descriptors.HtmxByHand, Descriptors.HtmxGetByHand, Descriptors.HtmxFormByHand, Descriptors.HtmxButtonByHand, Descriptors.HtmxLinkByHand, Descriptors.HtmxPostByHand,
            Descriptors.HtmxStreamByHand, Descriptors.HtmxSwapByHand, Descriptors.HtmxOnComponent, Descriptors.ImageByHand, Descriptors.ImageUnnamed,
            Descriptors.RegionRenderedWithContent);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!start.Compilation.ReferencedAssemblyNames.Any(a => a.Name == "Levee.Web") || Roles.IsTest(Roles.Of(start.Options)))
            {
                return;
            }
            start.RegisterOperationAction(OnSetup, OperationKind.Invocation, OperationKind.PropertyReference, OperationKind.ObjectCreation);
            start.RegisterSymbolAction(OnComponent, SymbolKind.NamedType);
            start.RegisterOperationAction(OnLiteral, OperationKind.Literal);
            var web = new Lazy<Markup>(() => Markup.Read(start.Options, start.CancellationToken));
            start.RegisterAdditionalFileAction(file => OnFile(file, web.Value));
        });
    }

    private static void OnSetup(OperationAnalysisContext context)
    {
        switch (context.Operation)
        {
            case IInvocationOperation invocation when FromAspNetCore(invocation.TargetMethod):
                var name = invocation.TargetMethod.Name;
                if (InteractiveSetup.Contains(name))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebInteractive, invocation.Syntax.GetLocation(), $"{name}()", "Blazor's circuit or WebAssembly"));
                }
                else if (Views.Contains(name))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebViews, invocation.Syntax.GetLocation(), $"{name}()", "<YourPage>"));
                }
                break;
            case IPropertyReferenceOperation { Property: { ContainingType.Name: "RenderMode" } property } reference
                when FromAspNetCore(property) && property.Name.StartsWith("Interactive", StringComparison.Ordinal):
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebInteractive, reference.Syntax.GetLocation(), $"RenderMode.{property.Name}", "an interactive render mode"));
                break;
            case IObjectCreationOperation { Type: { } type } creation when InteractiveModes.Contains(type.Name) && FromAspNetCore(type):
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebInteractive, creation.Syntax.GetLocation(), $"new {type.Name}()", "an interactive render mode"));
                break;
        }
    }

    /// <summary>A component's [StreamRendering] in C#; one a .razor file declares (@attribute) is read from its markup.</summary>
    private static void OnComponent(SymbolAnalysisContext context)
    {
        foreach (var attribute in context.Symbol.GetAttributes())
        {
            if (attribute.AttributeClass is { Name: "StreamRenderingAttribute" } type && FromAspNetCore(type)
                && !(attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is false)
                && attribute.ApplicationSyntaxReference is { } syntax)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebStreamRendering,
                    Location.Create(syntax.SyntaxTree, syntax.Span), context.Symbol.Name, context.Symbol.Name));
            }
        }
    }

    /// <summary>An htmx attribute's name as a string in C# (an attribute dictionary, a RenderTreeBuilder): markup written another way.</summary>
    private static void OnLiteral(OperationAnalysisContext context)
    {
        if (context.Operation.ConstantValue is { HasValue: true, Value: string text } && Htmx.IsOwned(text)
            && string.Equals(text, text.ToLowerInvariant(), StringComparison.Ordinal) && !Known.IsLeveeGenerated(context.Operation.Syntax.SyntaxTree))
        {
            var (rule, args) = Wired(context.Compilation, $"A string in {Path.GetFileName(context.Operation.Syntax.SyntaxTree.FilePath)}", $"\"{text}\"", text, null, null, null);
            context.ReportDiagnostic(Diagnostic.Create(rule, context.Operation.Syntax.GetLocation(), args));
        }
    }

    private static bool FromAspNetCore(ISymbol symbol) => symbol.ContainingAssembly?.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true;

    private static void OnFile(AdditionalFileAnalysisContext context, Markup web)
    {
        var path = context.AdditionalFile.Path;
        var name = Path.GetFileName(path);
        if (name.EndsWith(".razor.css", StringComparison.OrdinalIgnoreCase))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebScopedCss, Whole(path), name));
            return;
        }
        if (name.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebViews, Whole(path), name, Path.GetFileNameWithoutExtension(name)));
            return;
        }
        if (Markup.IsElement(path))
        {
            var tag = Path.GetFileNameWithoutExtension(path);
            // A shared project's element is held where it's defined, against every web's markup, not in each web that may show it.
            if (web.Owns(path) && !web.Shown.Contains(tag))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebElementUnused, Whole(path), tag));
            }
            return;
        }
        if (!name.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || context.AdditionalFile.GetText(context.CancellationToken) is not { } text)
        {
            return;
        }
        var source = Markup.Uncommented(text.ToString());
        foreach (Match mode in RenderMode.Matches(source))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebInteractive, At(path, text, mode), $"{name}'s @rendermode", "an interactive render mode"));
        }
        foreach (Match streamed in StreamRendering.Matches(source))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebStreamRendering, At(path, text, streamed), name, Path.GetFileNameWithoutExtension(name)));
        }
        foreach (Match script in BlazorScript.Matches(source))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebInteractive, At(path, text, script), $"{name}'s {script.Value}", "Blazor's script, which opens a circuit"));
        }
        foreach (var (element, attribute, request, href) in Htmx.ByHand(source, web.Prefixes))
        {
            var (rule, args) = Wired(context.Compilation, $"{name}'s <{element}>", source.Substring(attribute.Start, attribute.End - attribute.Start),
                attribute.Name, attribute.Value, element, request, href);
            context.ReportDiagnostic(Diagnostic.Create(rule, At(path, text, attribute.Start, attribute.End - attribute.Start), args));
        }
        foreach (Match quoted in Htmx.Quoted.Matches(source))
        {
            var (rule, args) = Wired(context.Compilation, $"A string in {name}", quoted.Value, quoted.Value.Trim('"', '\'', ' '), null, null, null);
            context.ReportDiagnostic(Diagnostic.Create(rule, At(path, text, quoted), args));
        }
        foreach (var (start, length, get) in RenderedRegions.Find(source))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.RegionRenderedWithContent, At(path, text, start, length),
                $"{name}'s <HxRegion>", get ?? "@<YourFragment>.For(<YourRouteValues>)"));
        }
        Images(context, path, name, text, source, web);
        foreach (Match found in Tag.Matches(source))
        {
            var tag = found.Groups[1].Value;
            var prefix = tag.Substring(0, tag.IndexOf('-'));
            if (!Reserved.Contains(tag) && web.Prefixes.Contains(prefix) && !web.Elements.Contains(tag))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebTagWithoutElement, At(path, text, found), tag, prefix, ClassName(tag)));
            }
        }
    }

    /// <summary>
    /// LEVEE042 in a component's markup: an <c>&lt;img&gt;</c> of its own (not a <c>&lt;picture&gt;</c>'s fallback) whose
    /// <c>src</c> is a relative path naming an image beside it, and each image beside it it gets no member for.
    /// </summary>
    private static void Images(AdditionalFileAnalysisContext context, string path, string name, SourceText text, string source, Markup web)
    {
        if (web.Images.Count == 0 || name.Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase) || web.Relative(path) is not { } relative)
        {
            return;
        }
        var folder = RazorComponent.Folder(relative);
        var beside = web.Images.Where(i => i.Folder == folder).ToList();
        if (beside.Count == 0)
        {
            return;
        }
        var component = RazorComponent.Sanitized(Path.GetFileNameWithoutExtension(name));
        foreach (var image in beside)
        {
            if (ComponentImages.Unnamed(image, beside, component) is { } why)
            {
                var fix = component == "Images"
                    ? "rename the component, so the class that holds its images can be named Images"
                    : $"rename the file so its name makes a member of its own, its words capitalized (<your-image>.png is {component}.Images.<YourImage>)";
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ImageUnnamed, Whole(path), image.File, component, why, fix));
            }
        }
        foreach (Match img in Img.Matches(source))
        {
            if (InPicture(source, img.Index) || Src.Match(img.Value) is not { Success: true } src)
            {
                continue;
            }
            var written = src.Groups["value"].Value;
            var file = written.Split('?', '#')[0].Trim();
            if (file.StartsWith("./", StringComparison.Ordinal))
            {
                file = file.Substring(2);
            }
            if (file.Length == 0 || file.IndexOfAny(['/', '\\', ':', '@']) >= 0
                || beside.FirstOrDefault(i => i.File == file) is not { } image || ComponentImages.Unnamed(image, beside, component) is not null)
            {
                continue;
            }
            var value = src.Groups["value"];
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ImageByHand, At(path, text, img.Index + value.Index, value.Length),
                name, written, image.File, component, Member(component, RazorComponent.TypeParameters(source), image.Member!), AltAttribute(img.Value)));
        }
    }

    /// <summary>
    /// The image's member as the component's own markup writes it in an attribute: <c>@TicketCard.Images.EmptyState</c>, or
    /// <c>@(Table&lt;TItem&gt;.Images.Stripe)</c> for a generic component, whose type arguments an implicit expression can't carry.
    /// </summary>
    private static string Member(string component, IReadOnlyList<string> typeParameters, string member) =>
        typeParameters.Count == 0 ? $"@{component}.Images.{member}" : $"@({component}<{string.Join(", ", typeParameters)}>.Images.{member})";

    /// <summary>The <c>&lt;img&gt;</c>'s alt as <c>&lt;Picture&gt;</c>'s, quoted so it pastes as written; a placeholder where it has none.</summary>
    private static string AltAttribute(string img)
    {
        if (Alt.Match(img) is not { Success: true } said)
        {
            return "Alt=\"<YourAltText>\"";
        }
        var alt = said.Groups["value"].Value;
        return alt.IndexOf('"') < 0 ? $"Alt=\"{alt}\"" : $"Alt='{alt}'";
    }

    /// <summary>Whether markup at <paramref name="at"/> is inside a <c>&lt;picture&gt;</c>, where an <c>&lt;img&gt;</c> is its sources' fallback.</summary>
    private static bool InPicture(string source, int at)
    {
        var before = source.Substring(0, at);
        var opened = PictureOpens.Matches(before).Cast<Match>().LastOrDefault()?.Index ?? -1;
        var closed = PictureCloses.Matches(before).Cast<Match>().LastOrDefault()?.Index ?? -1;
        return opened > closed;
    }

    /// <summary>
    /// Whether a link's <c>href</c> is a page of the web's as <c>&lt;HxLink&gt;</c> takes one: from the root, no tab or newline,
    /// backslash or dot segment, spelled or escaped. A Razor expression in it is taken as the page it renders.
    /// </summary>
    private static bool PageOfTheWeb(string href)
    {
        var end = href.IndexOfAny(['?', '#']);
        var path = end < 0 ? href : href.Substring(0, end);
        return path.StartsWith("/", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal) && path.IndexOf('\\') < 0
            && !href.Any(char.IsControl)
            && !path.Split('/').Any(s => Uri.UnescapeDataString(Uri.UnescapeDataString(s)) is var d && (d.Trim() is "." or ".." || d.IndexOfAny(['/', '\\']) >= 0));
    }

    /// <summary>LEVEE035's fragment, its route and its URL's values, where what was written by hand names none.</summary>
    private static readonly object[] NoFragment = ["<YourFragment>", "/<your-route>", "<YourRouteValues>"];

    /// <summary>Levee.Web's components, which write their own htmx.</summary>
    private static readonly ImmutableHashSet<string> Components = ImmutableHashSet.Create("HxRegion", "HxForm", "HxButton", "HxLink", "HxLive", "HxFeed");

    /// <summary>
    /// LEVEE035's message for an htmx attribute written by hand (<paramref name="name"/>, its <paramref name="value"/>), on
    /// <paramref name="element"/> beside the <paramref name="request"/> it sends, where the markup shows them. Its Fix shows
    /// the component that sends what the fragment answers: a GET fragment's region, a POST one's form or button by the
    /// element; where no fragment is found, the one the request written asks for.
    /// </summary>
    private static (DiagnosticDescriptor Rule, object[] Args) Wired(Compilation compilation, string where, string written, string name, string? value,
        string? element, Htmx.Attribute? request, string? href = null)
    {
        var component = element?.Substring(element.LastIndexOf('.') + 1);
        if (component is not null && Components.Contains(component))
        {
            return (Descriptors.HtmxOnComponent, [where, written, component]);
        }
        var said = value?.Trim() ?? "";
        switch (Htmx.Unprefixed(name))
        {
            case "sse-connect":
                return (Descriptors.HtmxStreamByHand,
                    [where, written, said.StartsWith("/", StringComparison.Ordinal) || said.StartsWith("@", StringComparison.Ordinal) ? said : "@<YourStreamUrl>"]);
            case "sse-swap":
                return (Descriptors.HtmxSwapByHand, [where, written, said.Length > 0 && said.IndexOf('@') < 0 ? said : "<your-event>"]);
        }
        var sends = request is not null ? Htmx.Unprefixed(request.Name) : Htmx.IsRequest(name) ? Htmx.Unprefixed(name) : null;
        if (sends is null)
        {
            // A link to a page of the web's that sends nothing of its own is a navigation: its swap is a tab's that keeps the reader's place.
            var page = href is not null && PageOfTheWeb(href);
            return (page && string.Equals(element, "a", StringComparison.OrdinalIgnoreCase) ? Descriptors.HtmxLinkByHand : Descriptors.HtmxByHand, [where, written]);
        }
        var (fragment, post) = Reached(compilation, request?.Value);
        var rule = !(post ?? sends != "hx-get") ? Descriptors.HtmxGetByHand
            : element?.ToLowerInvariant() switch
            {
                "form" => Descriptors.HtmxFormByHand,
                "button" => Descriptors.HtmxButtonByHand,
                _ => Descriptors.HtmxPostByHand,
            };
        return (rule, [where, written, .. fragment]);
    }

    /// <summary>
    /// The fragment a URL written by hand reaches, for LEVEE035's fix to name: its type, its route, and the values the URL
    /// fills its For with, a segment written <c>@Team</c> or <c>@(note.Id)</c> as that expression and a literal one as text;
    /// and whether it's posted to, null where no fragment is found.
    /// </summary>
    private static (object[] Fragment, bool? Post) Reached(Compilation compilation, string? url)
    {
        var path = url?.Trim().Split('?', '#')[0] ?? "";
        if (!path.StartsWith("/", StringComparison.Ordinal) || compilation.GetTypeByMetadataName("Levee.Web.FragmentAttribute") is not { } marker)
        {
            return (NoFragment, null);
        }
        var written = path.Substring(1).Split('/');
        foreach (var (type, route, post) in Fragments(compilation.GlobalNamespace, marker))
        {
            var segments = route.Substring(1).Split('/');
            if (segments.Length != written.Length)
            {
                continue;
            }
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var matches = true;
            for (var i = 0; i < segments.Length && matches; i++)
            {
                if (segments[i].StartsWith("{", StringComparison.Ordinal) && segments[i].EndsWith("}", StringComparison.Ordinal))
                {
                    values[segments[i].Substring(1, segments[i].Length - 2).Split(':')[0]] = written[i];
                }
                else
                {
                    matches = string.Equals(segments[i], written[i], StringComparison.OrdinalIgnoreCase);
                }
            }
            if (!matches)
            {
                continue;
            }
            var parameters = type.GetMembers("For").OfType<IMethodSymbol>().FirstOrDefault(m => m.IsStatic)?.Parameters.Select(p => (p.Name, (ITypeSymbol?)p.Type))
                ?? values.Keys.Select(k => (k, (ITypeSymbol?)null));
            var arguments = parameters.Select(p => values.TryGetValue(p.Item1, out var value) ? Argument(value, p.Item2) : "<YourRouteValues>");
            return ([type.Name, route, string.Join(", ", arguments)], post);
        }
        return (NoFragment, null);
    }

    /// <summary>A URL's segment as C#: <c>@Team</c> is Team, <c>@(note.Id)</c> is note.Id, and literal text a string where the For takes one.</summary>
    private static string Argument(string segment, ITypeSymbol? type) =>
        segment.StartsWith("@(", StringComparison.Ordinal) && segment.EndsWith(")", StringComparison.Ordinal) ? segment.Substring(2, segment.Length - 3)
        : segment.StartsWith("@", StringComparison.Ordinal) ? segment.Substring(1)
        : type is null || type.SpecialType == SpecialType.System_String ? Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(segment, quote: true)
        : $"<Your{type.Name}>";

    /// <summary>Every [Fragment] component the web can reach, its own and its shared Web projects', with its route and whether it's posted to.</summary>
    private static IEnumerable<(INamedTypeSymbol Type, string Route, bool Post)> Fragments(INamespaceSymbol root, INamedTypeSymbol marker)
    {
        var pending = new Stack<INamespaceOrTypeSymbol>([root]);
        while (pending.Count > 0)
        {
            var at = pending.Pop();
            if (at is INamespaceSymbol space)
            {
                foreach (var inner in space.GetNamespaceMembers().Where(n => !(space.IsGlobalNamespace && n.Name is "System" or "Microsoft" or "Internal" or "Windows")))
                {
                    pending.Push(inner);
                }
            }
            foreach (var type in at.GetTypeMembers())
            {
                if (type.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker)) is { } fragment
                    && fragment.ConstructorArguments.FirstOrDefault().Value is string route && route.StartsWith("/", StringComparison.Ordinal))
                {
                    // FragmentMethod.Post is 1.
                    yield return (type, route, fragment.NamedArguments.Any(a => a.Key == "Method" && a.Value.Value is 1));
                }
            }
        }
    }

    private static string ClassName(string tag) =>
        string.Concat(tag.Split('-').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));

    private static Location Whole(string path) => Location.Create(path, default, default);

    private static Location At(string path, SourceText text, Match match) => At(path, text, match.Index, match.Length);

    private static Location At(string path, SourceText text, int start, int length)
    {
        // Comments were blanked to the same length, so an offset in the uncommented source is the file's.
        var span = new TextSpan(start, length);
        return Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
    }

    /// <summary>The web's element files (its own and its shared projects'), and the tags its markup shows, read once for a compilation.</summary>
    private sealed class Markup(ImmutableHashSet<string> elements, ImmutableHashSet<string> prefixes, ImmutableHashSet<string> shown, string? project,
        IReadOnlyList<ComponentImages.Image> images)
    {
        /// <summary>The images beside the project's components, as its build listed them, each by its path in the project.</summary>
        public IReadOnlyList<ComponentImages.Image> Images { get; } = images;

        /// <summary>A file's path in the project, or null where it's not the project's or the project's directory isn't known.</summary>
        public string? Relative(string path) =>
            project is not null && Normalized(path) is var normalized && normalized.StartsWith(project, StringComparison.OrdinalIgnoreCase)
                ? normalized.Substring(project.Length)
                : null;

        public ImmutableHashSet<string> Elements { get; } = elements;

        public ImmutableHashSet<string> Prefixes { get; } = prefixes;

        public ImmutableHashSet<string> Shown { get; } = shown;

        /// <summary>Whether a file is the project's own rather than a shared Web project's it references.</summary>
        public bool Owns(string path) => project is null || Normalized(path).StartsWith(project, StringComparison.OrdinalIgnoreCase);

        private static string Normalized(string path) => path.Replace('\\', '/');

        /// <summary>A web's element file: ui/src/elements/&lt;tag&gt;.ts.</summary>
        public static bool IsElement(string path)
        {
            var normalized = path.Replace('\\', '/');
            return normalized.EndsWith(".ts", StringComparison.Ordinal) && !normalized.EndsWith(".d.ts", StringComparison.Ordinal)
                && normalized.Contains("/src/elements/") && normalized.IndexOf('/', normalized.LastIndexOf("/src/elements/", StringComparison.Ordinal) + 14) < 0;
        }

        /// <summary>Razor and HTML comments blanked to spaces, so what's commented out isn't markup, and offsets hold.</summary>
        public static string Uncommented(string source) => Comments.Replace(source, m => Regex.Replace(m.Value, @"[^\n]", " "));

        public static Markup Read(AnalyzerOptions options, CancellationToken ct)
        {
            var elements = options.AdditionalFiles.Where(f => IsElement(f.Path)).Select(f => Path.GetFileNameWithoutExtension(f.Path)).ToImmutableHashSet();
            var prefixes = elements.Concat(LeveeTags).Where(t => t.IndexOf('-') > 0).Select(t => t.Substring(0, t.IndexOf('-'))).ToImmutableHashSet();
            if (options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(PrefixProperty, out var declared) && declared.Trim().TrimEnd('-') is { Length: > 0 } prefix)
            {
                prefixes = prefixes.Add(prefix);
            }
            var shown = options.AdditionalFiles
                .Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f.Path) == WebsMarkup)
                .SelectMany(f => f.GetText(ct) is { } text ? Tag.Matches(Uncommented(text.ToString())).Cast<Match>().Select(m => m.Groups[1].Value) : [])
                .ToImmutableHashSet();
            var project = options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(ProjectDirProperty, out var dir) && dir.Trim().Length > 0
                ? Normalized(dir.Trim()).TrimEnd('/') + "/"
                : null;
            var listing = options.AdditionalFiles.FirstOrDefault(f => ComponentImages.IsListing(f.Path))?.GetText(ct)?.ToString();
            return new Markup(elements.Union(LeveeTags), prefixes, shown, project, listing is null ? [] : ComponentImages.Read(listing));
        }
    }
}
