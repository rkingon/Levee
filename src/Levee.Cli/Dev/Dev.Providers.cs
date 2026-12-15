using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Levee.Cli;

internal static partial class Dev
{
    /// <summary>The flags a run chooses its providers by, each <c>--&lt;way&gt; &lt;provider&gt;</c>, repeatable.</summary>
    internal static readonly IReadOnlyList<string> ProviderFlags = [.. DevProviders.Choosable];

    /// <summary>
    /// The run's choices for its providers (<c>--real</c>, <c>--off</c>, <c>--record</c>, <c>--scenario p=name</c>), each held to a
    /// provider a Host this run starts in Development declares, in its project or one it references: a name no such Host has
    /// would change nothing, and a run told <c>--off</c> would reach the vendor anyway.
    /// </summary>
    internal static DevProviders Providers(Args args, IReadOnlyList<Runnable> chosen, Func<string, string?> inherited)
    {
        var ways = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var way in ProviderFlags)
        {
            foreach (var provider in args.Options(way))
            {
                if (ways.TryGetValue(provider, out var already))
                {
                    throw new CliException($"--{already} {provider} and --{way} {provider} choose two ways for one provider. Fix: choose one.");
                }
                ways[provider] = way;
            }
        }
        var scenarios = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chosenScenario in args.Options("scenario"))
        {
            var pair = chosenScenario.Split('=', 2);
            if (pair.Length != 2 || pair[0].Length == 0 || pair[1].Length == 0)
            {
                throw new CliException($"--scenario {chosenScenario} isn't <provider>=<scenario>. Fix: --scenario zip_lookup=rate_limited, a scenario its [StandIn(..., Scenario = \"rate_limited\")] names.");
            }
            if (ways.TryGetValue(pair[0], out var way) && way != "record")
            {
                throw new CliException($"--scenario {chosenScenario} chooses a stand-in's scenario for {pair[0]}, which --{way} {pair[0]} takes off the stand-in. Fix: choose one.");
            }
            if (!scenarios.TryAdd(pair[0], pair[1]))
            {
                throw new CliException($"--scenario names two scenarios for {pair[0]}. Fix: choose one.");
            }
        }
        if (ways.Count == 0 && scenarios.Count == 0)
        {
            return DevProviders.None;
        }
        var declared = Declared(chosen.Where(r => !r.Web && EnvironmentOf(r, inherited).Development).Select(r => r.Project));
        if (ways.Keys.Concat(scenarios.Keys).Distinct(StringComparer.Ordinal).Where(p => !declared.Contains(p)).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } unknown)
        {
            throw new CliException($"{string.Join(", ", unknown)}: no Host this run starts in Development declares {(unknown.Count == 1 ? "it" : "them")}, so the choice would change nothing. "
                + $"Fix: name one of {(declared.Count == 0 ? "none (the Hosts this run starts declare no provider)" : string.Join(", ", declared.Order(StringComparer.Ordinal)))}, "
                + "as its [Provider(\"<name>\")] names it, or start the Host that declares it.");
        }
        return new DevProviders(ways, scenarios);
    }

    /// <summary>The providers declared (<c>[Provider("name")]</c>) in each of <paramref name="hosts"/> and every project it references.</summary>
    internal static HashSet<string> Declared(IEnumerable<string> hosts)
    {
        var projects = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(hosts.Select(Path.GetFullPath));
        while (pending.TryPop(out var project))
        {
            if (!File.Exists(project) || !projects.Add(project))
            {
                continue;
            }
            foreach (var referenced in Check.ReferencesOf(project))
            {
                pending.Push(referenced);
            }
        }
        // Read before the build (a run may skip it), so from the source: its comments out, so a declaration commented away isn't
        // one, and a name given by a constant (Provider(Names.Billing)) read as the constant's string.
        var sources = projects.Select(p => Path.GetDirectoryName(p)!)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
            .Distinct(StringComparer.Ordinal)
            .Select(f => Uncommented(File.ReadAllText(f)))
            .ToList();
        var constants = sources.SelectMany(s => ConstantDeclared().Matches(s)).ToLookup(m => m.Groups["id"].Value, m => m.Groups["value"].Value, StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in sources.SelectMany(s => ProviderDeclared().Matches(s)))
        {
            if (match.Groups["name"].Success)
            {
                declared.Add(match.Groups["name"].Value);
            }
            else
            {
                declared.UnionWith(constants[match.Groups["id"].Value]);
            }
        }
        return declared;
    }

    /// <summary><paramref name="source"/> with its comments blanked, its strings kept as written.</summary>
    private static string Uncommented(string source) =>
        CommentOrString().Replace(source, m => m.Value.StartsWith('/') ? new string(' ', m.Length) : m.Value);

    [GeneratedRegex("""@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+'|//[^\n]*|/\*[\s\S]*?\*/""")]
    private static partial Regex CommentOrString();

    [GeneratedRegex("""\[\s*(?:Levee\.Http\.)?Provider(?:Attribute)?\s*\(\s*(?:"(?<name>[^"]+)"|(?:@?\w+\s*\.\s*)*(?<id>\w+))\s*[,)]""")]
    private static partial Regex ProviderDeclared();

    [GeneratedRegex("""\bconst\s+string\s+(?<id>\w+)\s*=\s*"(?<value>[^"\\]+)"\s*;""")]
    private static partial Regex ConstantDeclared();

    /// <summary>
    /// Sets the run's provider choices, and where the checkout keeps recorded answers, on a Host dev runs in Development, and
    /// removes both from every other process, as the collector's are (<see cref="Hand"/>): every run hands the recordings, so
    /// what one run recorded a later one replays.
    /// </summary>
    internal static void HandProviders(ProcessStartInfo start, Runnable? runnable, Func<string, string?> inherited, DevProviders providers, string recordings)
    {
        if (runnable is { Web: false } && EnvironmentOf(runnable, inherited).Development)
        {
            if (providers.Ways.Count + providers.Scenarios.Count > 0)
            {
                start.Environment[DevProviders.Variable] = providers.Written();
            }
            else
            {
                start.Environment.Remove(DevProviders.Variable);
            }
            start.Environment[DevProviders.RecordingsVariable] = recordings;
            return;
        }
        start.Environment.Remove(DevProviders.Variable);
        start.Environment.Remove(DevProviders.RecordingsVariable);
    }

    /// <summary>Where the checkout keeps what <c>--record</c> saved: under its <c>.levee</c>, ignored by git.</summary>
    internal static string Recordings(string root) => Path.Combine(root, ".levee", "recordings");
}
