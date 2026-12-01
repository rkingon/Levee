using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE037: a [Secret] of a settings record set in an appsettings file the project carries (every one, Development's and a test's too),
/// which is committed with the code. Its secrets are those its own records and its references' publish.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SettingsAnalyzer : DiagnosticAnalyzer
{
    // As Levee's build gives them to the analyzers (appsettings*.json), so a file it hands over is never left unread.
    private static readonly Regex AppSettings = new(@"^appsettings.*\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.CommittedSecret);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationAction(Analyze);
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        // A test's files are committed too, so a test sets its secrets in the configuration it composes with.
        if (Roles.Of(context.Options) == Role.None)
        {
            return;
        }
        var files = context.Options.AdditionalFiles.Where(f => AppSettings.IsMatch(Path.GetFileName(f.Path))).ToList();
        if (files.Count == 0)
        {
            return;
        }
        // By the key as declared, which the configuration reads whatever its case in a file.
        var secrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { context.Compilation.Assembly }.Concat(context.Compilation.SourceModule.ReferencedAssemblySymbols)
            .SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeSettingsAttribute" && a.ConstructorArguments.Length == 2)
            .SelectMany(a => a.ConstructorArguments[1].Values.Select(v => $"{a.ConstructorArguments[0].Value}:{v.Value}")))
        {
            secrets[key] = key;
        }
        if (secrets.Count == 0)
        {
            return;
        }
        foreach (var file in files)
        {
            if (file.GetText(context.CancellationToken) is not { } text)
            {
                continue;
            }
            foreach (var (key, span) in JsonValues.Set(text.ToString()))
            {
                if (secrets.TryGetValue(key, out var declared))
                {
                    var location = Location.Create(file.Path, span, text.Lines.GetLinePositionSpan(span));
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.CommittedSecret, location, Path.GetFileName(file.Path), declared,
                        declared.Replace(":", "__")));
                }
            }
        }
    }
}

/// <summary>
/// The values a configuration file sets, by the key .NET's JSON provider reads each as (<c>Acme:Key</c>, an array's items
/// by index), with where each is: what holds no value (<c>""</c>, <c>null</c>, an empty object) sets nothing. Comments and
/// trailing commas are read as the provider reads them; a file it can't read sets nothing here, and fails the app's start.
/// </summary>
internal static class JsonValues
{
    public static IEnumerable<(string Key, TextSpan Span)> Set(string json)
    {
        var found = new List<(string, TextSpan)>();
        try
        {
            var at = 0;
            Skip(json, ref at);
            if (at < json.Length && json[at] == '{')
            {
                Value(json, ref at, "", found);
            }
        }
        catch (FormatException)
        {
            return [];
        }
        return found;
    }

    private static void Value(string json, ref int at, string path, List<(string, TextSpan)> found)
    {
        Skip(json, ref at);
        if (at >= json.Length)
        {
            throw new FormatException();
        }
        var start = at;
        switch (json[at])
        {
            case '{':
                at++;
                Members(json, ref at, path, found, '}', (ref int i) => Text(json, ref i));
                return;
            case '[':
                at++;
                var index = 0;
                Members(json, ref at, path, found, ']', (ref int _) => (index++).ToString(System.Globalization.CultureInfo.InvariantCulture));
                return;
            case '"':
                if (Text(json, ref at).Length > 0)
                {
                    found.Add((path, TextSpan.FromBounds(start, at)));
                }
                return;
            default:
                while (at < json.Length && json[at] is not (',' or '}' or ']') && !char.IsWhiteSpace(json[at]) && json[at] != '/')
                {
                    at++;
                }
                if (at == start)
                {
                    throw new FormatException();
                }
                if (json.Substring(start, at - start) != "null")
                {
                    found.Add((path, TextSpan.FromBounds(start, at)));
                }
                return;
        }
    }

    private delegate string Name(ref int at);

    private static void Members(string json, ref int at, string path, List<(string, TextSpan)> found, char end, Name name)
    {
        while (true)
        {
            Skip(json, ref at);
            if (at >= json.Length)
            {
                throw new FormatException();
            }
            if (json[at] == end)
            {
                at++;
                return;
            }
            var key = name(ref at);
            if (end == '}')
            {
                Skip(json, ref at);
                if (at >= json.Length || json[at] != ':')
                {
                    throw new FormatException();
                }
                at++;
            }
            Value(json, ref at, path.Length == 0 ? key : $"{path}:{key}", found);
            Skip(json, ref at);
            if (at < json.Length && json[at] == ',')
            {
                at++;
            }
        }
    }

    private static string Text(string json, ref int at)
    {
        if (json[at] != '"')
        {
            throw new FormatException();
        }
        var text = new System.Text.StringBuilder();
        for (at++; at < json.Length; at++)
        {
            var c = json[at];
            if (c == '"')
            {
                at++;
                return text.ToString();
            }
            if (c == '\\' && at + 1 < json.Length)
            {
                c = json[++at];
                if (c == 'u' && at + 4 < json.Length)
                {
                    text.Append((char)Convert.ToInt32(json.Substring(at + 1, 4), 16));
                    at += 4;
                    continue;
                }
                text.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => c });
                continue;
            }
            text.Append(c);
        }
        throw new FormatException();
    }

    private static void Skip(string json, ref int at)
    {
        while (at < json.Length)
        {
            if (char.IsWhiteSpace(json[at]))
            {
                at++;
            }
            else if (json[at] == '/' && at + 1 < json.Length && json[at + 1] == '/')
            {
                while (at < json.Length && json[at] != '\n')
                {
                    at++;
                }
            }
            else if (json[at] == '/' && at + 1 < json.Length && json[at + 1] == '*')
            {
                var close = json.IndexOf("*/", at + 2, StringComparison.Ordinal);
                at = close < 0 ? throw new FormatException() : close + 2;
            }
            else
            {
                return;
            }
        }
    }
}
