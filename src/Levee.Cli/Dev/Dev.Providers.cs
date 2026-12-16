using System.Diagnostics;
using System.Reflection;

namespace Levee.Cli;

internal static partial class Dev
{
    /// <summary>The flags a run chooses its providers by, each <c>--&lt;way&gt; &lt;provider&gt;</c>, repeatable.</summary>
    internal static readonly IReadOnlyList<string> ProviderFlags = [.. DevProviders.Choosable];

    /// <summary>
    /// The run's choices for its providers (<c>--real</c>, <c>--off</c>, <c>--record</c>, <c>--scenario p=name</c>), as its flags
    /// say them: each is held to a declared provider once the Hosts are built (<see cref="HoldToDeclaredAsync"/>).
    /// </summary>
    internal static DevProviders Providers(Args args)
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
        return ways.Count == 0 && scenarios.Count == 0 ? DevProviders.None : new DevProviders(ways, scenarios);
    }

    /// <summary>
    /// Each of the run's choices held to a provider a Host it starts in Development declares, as that Host's build compiled
    /// it (its assembly and every one of the app's it references): a name no such Host has would change nothing, and a run
    /// told <c>--off</c> would reach the vendor anyway. Read after the run's build, or from the build there is under
    /// <c>--no-build</c>.
    /// </summary>
    internal static async Task HoldToDeclaredAsync(DevProviders choices, IReadOnlyList<Runnable> chosen, Func<string, string?> inherited, CancellationToken ct)
    {
        if (choices.Ways.Count + choices.Scenarios.Count == 0)
        {
            return;
        }
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var host in Declaring(chosen, inherited))
        {
            declared.UnionWith(DeclaredIn(await BuiltAsync(host, ct)));
        }
        Undeclared(choices, declared);
    }

    /// <summary>The Hosts a run's choices reach: those it starts in Development.</summary>
    internal static IEnumerable<Runnable> Declaring(IReadOnlyList<Runnable> chosen, Func<string, string?> inherited) =>
        chosen.Where(r => !r.Web && EnvironmentOf(r, inherited).Development);

    /// <summary>Refuses a choice naming a provider none of <paramref name="declared"/> is.</summary>
    internal static void Undeclared(DevProviders choices, IReadOnlySet<string> declared)
    {
        if (choices.Ways.Keys.Concat(choices.Scenarios.Keys).Distinct(StringComparer.Ordinal).Where(p => !declared.Contains(p)).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } unknown)
        {
            throw new CliException($"{string.Join(", ", unknown)}: no Host this run starts in Development declares {(unknown.Count == 1 ? "it" : "them")}, so the choice would change nothing. "
                + $"Fix: name one of {(declared.Count == 0 ? "none (the Hosts this run starts declare no provider)" : string.Join(", ", declared.Order(StringComparer.Ordinal)))}, "
                + "as its [Provider(\"<name>\")] names it, or start the Host that declares it.");
        }
    }

    /// <summary>Where <paramref name="host"/>'s build is, evaluated and never built here: the run built it, or was told not to.</summary>
    private static async Task<CatalogCommand.Build> BuiltAsync(Runnable host, CancellationToken ct)
    {
        try
        {
            return await CatalogCommand.BuildAsync(host.Project, noBuild: true, ct, directory: Path.GetDirectoryName(host.Project));
        }
        catch (CliException)
        {
            throw new CliException($"{host.Name} has no build to read its providers from, which --real, --off, --record and --scenario are held to. "
                + "Fix: run dotnet levee dev without --no-build, or build it first.");
        }
    }

    /// <summary>The providers a build declares (<c>[Provider("name")]</c>), as compiled: in its assembly and every roled one it references.</summary>
    internal static HashSet<string> DeclaredIn(CatalogCommand.Build build)
    {
        var graph = CatalogCommand.Graph(build.Target, build.Packages);
        using var context = new MetadataLoadContext(new PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. graph]));
        return graph.Where(CatalogCommand.Roled).Select(context.LoadFromAssemblyPath).SelectMany(CatalogCommand.Types)
            .Select(t => t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == "Levee.Http.ProviderAttribute"))
            .Select(d => d is { ConstructorArguments: [{ Value: string name }] } ? name : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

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
