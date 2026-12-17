using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Docs.Tests;

/// <summary>
/// What a Fix or a Shape tells a Host to write for sign-in compiles: every <c>builder.AddLeveeHost(host =&gt; host.Identity(...))</c>
/// a message or a Brief writes is compiled against Levee.Identity's real options and ASP.NET Core's authentication, its
/// placeholders the app's to fill and nothing else. A string where a type is asked, a member that isn't there, or a literal
/// "..." fails here, never in an app.
/// </summary>
public sealed partial class FixesCompileTests
{
    private const string Head = "builder.AddLeveeHost(host => host.Identity(";

    /// <summary>
    /// The arguments a message whose sign-in fragment holds a format item is raised with, as one of its raisers gives them; a
    /// fragment holding one not given here compiles with "Arg" in its place, which fails, so a new templated Fix says its own.
    /// </summary>
    private static readonly Dictionary<string, object[][]> Raised = new(StringComparer.Ordinal)
    {
        ["LEVEE280"] = [["AddGoogle", "AddGoogle(<YourConfigureOptions>)"], ["AddOAuth", "AddOAuth(\"acme\", \"Acme\", <YourConfigureOptions>)"]],
        ["NotAPath"] = [["Authorize", "\"authorize\"", "a path starts with /", "/connect/authorize"], ["Pages.Login", "\"login\"", "a path starts with /", "unset"]],
        ["Overlapping"] = [["o.Paths.Authorize", "/connect", "o.Paths.Token", "/connect/token"], ["o.Paths.Pages.Login", "/login", "o.Paths.Account", "/"]],
        ["SharedMoved"] = [["o.Paths.Account", "/ops", "Operations", "/ops"]],
        ["Taken"] = [["Paths.Token", "/connect/token", "the app's /connect/token"]],
        ["VouchUnoffered"] = [["google"]],
    };

    [Fact]
    public void Every_sign_in_composition_a_fix_or_shape_writes_compiles()
    {
        var fragments = Fragments().ToList();
        Assert.NotEmpty(fragments);

        var source = new StringBuilder("""
            using System;
            using Levee;
            using Levee.Identity;
            using Microsoft.AspNetCore.Authentication;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;

            internal static class YourAuthentication
            {
                public static AuthenticationBuilder AddYourScheme(this AuthenticationBuilder auth, object? options = null) => auth;
            }

            // The app's own types a Shape makes, as the Shape says they are.
            internal sealed record YourKeepGuestWork(string ScopeKey, string Member) : IOperation<Unit>, IScopedOperation;

            internal static class Fragments
            {
                private static void Check(Action<LeveeIdentityOptions> configure, Action<AuthenticationBuilder>? authentication = null) { }

            """);
        for (var i = 0; i < fragments.Count; i++)
        {
            source.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"    private static void F{i}(WebApplicationBuilder builder) {{ Check({Fillable(fragments[i].Arguments)}); }}");
        }
        source.AppendLine("}");
        var tree = CSharpSyntaxTree.ParseText(source.ToString(), path: "Fragments.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Fragments", [tree], References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var failed = compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (Line: d.Location.GetLineSpan().StartLinePosition.Line, d))
            .Select(e => tree.GetText().Lines[e.Line].ToString() is var line && FragmentLine().Match(line) is { Success: true } at
                ? $"{fragments[int.Parse(at.Groups["i"].Value, System.Globalization.CultureInfo.InvariantCulture)].Where}: {e.d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)} in {line.Trim()}"
                : e.d.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.True(failed.Count == 0, string.Join(Environment.NewLine, failed));
    }

    /// <summary>
    /// The sign-in fragments, as each message reads raised (<see cref="Raised"/>, else "Arg" for each item) and each Brief's
    /// Shape reads: the arguments given <c>host.Identity</c>, balanced, a quoted string's parentheses its own.
    /// </summary>
    private static IEnumerable<(string Where, string Arguments)> Fragments()
    {
        var messages = ReferencePages.Checks().Concat(ReferencePages.RunTimeCheckList()).Select(c => (Where: c.Name, Format: c.Message))
            .Concat(ReferencePages.Descriptors.Select(d => (Where: d.Id, Format: d.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            .SelectMany(m => (Raised.TryGetValue(m.Where, out var given) ? given : [[.. Enumerable.Repeat<object>("Arg", 10)]])
                .Select(args => (m.Where, Text: string.Format(System.Globalization.CultureInfo.InvariantCulture, m.Format, args))));
        var shapes = ReferencePages.Needs().Split('\n').Select(l => (Where: "needs.md", Text: System.Net.WebUtility.HtmlDecode(l)));
        foreach (var (where, text) in messages.Concat(shapes))
        {
            for (var at = text.IndexOf(Head, StringComparison.Ordinal); at >= 0; at = text.IndexOf(Head, at + Head.Length, StringComparison.Ordinal))
            {
                yield return (where, Balanced(text, at + Head.Length));
            }
        }
    }

    /// <summary>The text from <paramref name="from"/> up to the parenthesis closing the one opened just before it.</summary>
    private static string Balanced(string text, int from)
    {
        var (depth, quoted) = (0, false);
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' && text[i - 1] != '\\')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && depth-- == 0)
            {
                return text[from..i];
            }
        }
        return text[from..];
    }

    /// <summary>
    /// <paramref name="code"/> with each placeholder the app fills as the app would: a lambda's whole body (<c>o =&gt; &lt;YourSignIn&gt;</c>)
    /// a block, a value made of the app's own type (<c>new &lt;YourX&gt;(...)</c>) one of the type declared here as the Shape
    /// says it is, a method named for the app's scheme (<c>Add&lt;YourScheme&gt;</c>) one standing for it, any other value
    /// the app's. A placeholder in a string is its text.
    /// </summary>
    private static string Fillable(string code)
    {
        var parts = Quoted().Split(code);
        for (var i = 0; i < parts.Length; i += 2)
        {
            var part = WholeBody().Replace(parts[i], "=> { }");
            part = Made().Replace(part, m => "new " + m.Groups["type"].Value + "(");
            part = NamedFor().Replace(part, m => m.Groups["name"].Value + m.Groups["placeholder"].Value);
            parts[i] = Placeholder().Replace(part, "default!");
        }
        return string.Concat(parts.Select((p, i) => i % 2 == 0 ? p : $"\"{p}\""));
    }

    private static readonly Lazy<MetadataReference[]> References = new(() =>
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. new[]
            {
                AppContext.BaseDirectory,
                Path.GetDirectoryName(typeof(object).Assembly.Location)!,
                Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly.Location)!,
            }
            .SelectMany(d => Directory.GetFiles(d, "*.dll"))
            .Where(p => seen.Add(Path.GetFileName(p)) && IsAssembly(p))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))];
    });

    private static bool IsAssembly(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"F(?<i>\d+)\(WebApplicationBuilder builder\)")]
    private static partial Regex FragmentLine();

    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"=>\s*<[Yy]our[A-Za-z]+>(?=\s*([,)]|$))")]
    private static partial Regex WholeBody();

    [GeneratedRegex(@"new\s+<(?<type>[Yy]our[A-Za-z]+)>\(")]
    private static partial Regex Made();

    [GeneratedRegex(@"(?<name>[A-Za-z_][A-Za-z0-9_]*)<(?<placeholder>[Yy]our[A-Za-z]+)>(?=\()")]
    private static partial Regex NamedFor();

    [GeneratedRegex(@"<[Yy]our[A-Za-z]+>")]
    private static partial Regex Placeholder();
}
