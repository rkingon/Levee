using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee check</c>: the app against Levee's rules, every project's findings at once. One project's errors stop the
/// build of everything after it, so the solution is compiled once without analyzers, then each project is analyzed alone.
/// A project that publishes its catalog (<c>catalog.json</c> beside it) is held to it too, as <c>dotnet levee diff</c> holds
/// it: check is the one gate an app runs, and a contract change no rule can see from the code alone still strands a client.
/// </summary>
internal static partial class Check
{
    public const string Command = "check";

    /// <param name="Suppressed">The reason it was silenced, when it was: debt a migration may carry, never a green check.</param>
    public sealed record Finding(string Rule, string Project, string? File, int? Line, string Message, string? Suppressed = null);

    /// <summary>
    /// An entry of <c>--json</c>: a finding, or a project whose findings aren't all known (<c>Incomplete</c>, its rule null),
    /// so a reader counting entries never takes an unfinished check for a green one.
    /// </summary>
    /// <param name="Breaking">For a change the published catalog doesn't record (rule <c>catalog</c>, its file the catalog): whether it strands a client or a queued job.</param>
    internal sealed record Entry(string? Rule, string Project, string? File, int? Line, string Message, string? Suppressed, bool Incomplete, bool? Breaking = null);

    /// <summary>A project's published catalog, and what its build changes that the catalog doesn't record, or why they weren't compared.</summary>
    private sealed record Published(string ProjectFile, string Catalog, IReadOnlyList<CatalogChange> Changes, string? Uncompared = null)
    {
        public string Project => Path.GetFileNameWithoutExtension(ProjectFile);
    }

    private const string CatalogRule = "catalog";

    public static List<string> ProjectsOf(string solution)
    {
        var dir = Path.GetDirectoryName(solution)!;
        var text = File.ReadAllText(solution);
        var paths = solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            ? System.Xml.Linq.XDocument.Parse(text).Descendants("Project").Select(p => (string?)p.Attribute("Path"))
            : SlnProject().Matches(text).Select(m => (string?)m.Groups["path"].Value);
        return [.. paths.OfType<string>()
            .Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(p => Path.GetFullPath(Path.Combine(dir, p.Replace('\\', Path.DirectorySeparatorChar))))
            .Where(File.Exists)
            .Distinct()];
    }

    [GeneratedRegex(@"^Project\(""[^""]*""\)\s*=\s*""[^""]*"",\s*""(?<path>[^""]+)""", RegexOptions.Multiline)]
    private static partial Regex SlnProject();

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var root = RealPath(args.Count > 0 ? Path.GetFullPath(args.Positional(0, "the app"), workingDirectory) : Files.AppRoot(workingDirectory));
        var solution = Directory.EnumerateFiles(root, "*.slnx").Concat(Directory.EnumerateFiles(root, "*.sln")).FirstOrDefault()
            ?? throw new CliException($"No solution in {root}.");

        // This pass alone builds without the rules; the token, in the property and the environment both, says it's check's.
        var token = Guid.NewGuid().ToString("N");
        var (compiled, log) = await DotnetAsync(new Dictionary<string, string> { ["LEVEE_CHECK_TOKEN"] = token }, ct,
            "build", solution, "-p:RunAnalyzers=false", $"-p:LeveeCheck={token}", "-nologo", "-v:q");
        // The generator's rules (LEVEE101-111) run in this pass too: a project they fail is a finding, not a broken app, though
        // the projects that reference it can't compile past it.
        var findings = new ConcurrentBag<Finding>(compiled ? [] : Parse(log));
        // Partway through a migration some projects don't compile yet: the rest are still worth taking stock of.
        var broken = compiled ? [] : Broken(log);
        if (!compiled && findings.IsEmpty && broken.Count == 0)
        {
            throw new CliException($"The app doesn't compile, analyzers aside; fix that first:{Environment.NewLine}{log}");
        }

        // The solution's projects, the ones it compiled: a template or a sample beside them isn't the app.
        var projects = ProjectsOf(solution);
        // The compiler's error log is the one record of what a suppression silenced: the build output omits it.
        var logs = Directory.CreateTempSubdirectory("levee-check-");
        var unfinished = new ConcurrentDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var unscripted = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        try
        {
            await InOrderAsync(projects, Math.Max(1, Environment.ProcessorCount / 2), async project =>
            {
                var (analyzed, text) = await DotnetAsync(ct, "build", project, "--no-dependencies", "--no-restore", "-nologo", "-v:q", $"-p:LeveeCheckLogs={logs.FullName}");
                foreach (var finding in Parse(text))
                {
                    findings.Add(finding);
                }
                if (Unfinished(analyzed, text) is { } errors)
                {
                    unfinished[Path.GetFileNameWithoutExtension(project)] = errors;
                }
                if (ScriptsUnchecked(text) is { } why)
                {
                    unscripted[Path.GetFileNameWithoutExtension(project)] = why;
                }
            });
            foreach (var errorLog in logs.EnumerateFiles("*.sarif"))
            {
                foreach (var finding in Suppressed(errorLog.FullName, errorLog.Name[..errorLog.Name.LastIndexOf('~')]))
                {
                    findings.Add(finding);
                }
            }
        }
        finally
        {
            logs.Delete(recursive: true);
        }

        var published = await PublishedAsync(projects, compiled, ct);
        var unrecorded = published.Where(p => p.Changes.Count > 0).ToList();
        var uncompared = published.Where(p => p.Uncompared is not null).ToList();
        var distinct = findings.Distinct().OrderBy(f => f.Rule, StringComparer.Ordinal).ThenBy(f => f.Project, StringComparer.Ordinal)
            .ThenBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line).ToList();
        // A project that doesn't compile fails its analyzed build too: it's named once, as broken.
        var incomplete = unfinished.Where(p => !broken.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        var scriptless = unscripted.Where(p => !broken.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        if (args.Flag("json"))
        {
            List<Entry> entries = [
                .. distinct.Select(f => new Entry(f.Rule, f.Project, f.File, f.Line, f.Message, f.Suppressed, Incomplete: false)),
                .. broken.Select(p => new Entry(null, p, null, null, "Doesn't compile, analyzers aside, so its findings and those of the projects that reference it aren't all here.", null, Incomplete: true)),
                .. incomplete.Select(p => new Entry(null, p.Key, null, null, Unanalyzed(p.Value), null, Incomplete: true)),
                .. scriptless.Select(p => new Entry(null, p.Key, null, null, p.Value, null, Incomplete: true)),
                .. uncompared.Select(p => new Entry(null, p.Project, p.Catalog, null, p.Uncompared!, null, Incomplete: true)),
                .. unrecorded.SelectMany(p => p.Changes.Select(c => new Entry(CatalogRule, p.Project, p.Catalog, null, Diff.Line(c), null, Incomplete: false, c.Breaking))),
            ];
            await output.WriteLineAsync(JsonSerializer.Serialize(entries, LeveeJson.Options));
            return entries.Count == 0 ? 0 : 1;
        }
        if (broken.Count > 0)
        {
            await output.WriteLineAsync($"{broken.Count} of {projects.Count} projects don't compile, analyzers aside, so their findings and those of projects that reference them aren't all here: "
                + string.Join(", ", broken));
        }
        if (incomplete.Count > 0)
        {
            await output.WriteLineAsync($"{incomplete.Count} of {projects.Count} projects' analyzed builds failed on more than Levee's rules, so their analysis is incomplete "
                + "and their findings aren't all here. Fix: clear every error but Levee's (dotnet build the project lists them), then check again.");
            foreach (var (project, errors) in incomplete)
            {
                await output.WriteLineAsync($"  {project}");
                foreach (var error in errors.Take(5))
                {
                    await output.WriteLineAsync($"      {error.Replace(root + Path.DirectorySeparatorChar, "", StringComparison.Ordinal)}");
                }
                if (errors.Count is 0 or > 5)
                {
                    await output.WriteLineAsync(errors.Count == 0 ? "      (its build failed with no error in its output)" : $"      and {errors.Count - 5} more");
                }
            }
        }
        foreach (var (project, unrun) in scriptless)
        {
            await output.WriteLineAsync($"{project}: {unrun}");
        }
        foreach (var p in uncompared)
        {
            await output.WriteLineAsync($"{Path.GetRelativePath(root, p.Catalog)}: not compared. {p.Uncompared}");
        }
        foreach (var p in unrecorded)
        {
            await Diff.WriteAsync(p.Changes, Path.GetRelativePath(root, p.Catalog), Diff.WriteCommand(Path.GetRelativePath(root, p.ProjectFile)), output);
        }
        if (distinct.Count == 0 && broken.Count == 0 && incomplete.Count == 0 && scriptless.Count == 0 && unrecorded.Count == 0 && uncompared.Count == 0)
        {
            await output.WriteLineAsync($"No LEVEE findings in {projects.Count} projects."
                + (published.Count == 0 ? "" : $" The catalog the build serves is the one published ({string.Join(", ", published.Select(p => Path.GetRelativePath(root, p.Catalog)))})."));
            return 0;
        }
        List<string> contract = [
            .. unrecorded.Select(p => $"{Path.GetRelativePath(root, p.Catalog)} doesn't record {Diff.Count(p.Changes.Count)} the build makes"
                + (p.Changes.Count(c => c.Breaking) is var breaking and > 0 ? $" ({breaking} breaking)" : "")),
            .. uncompared.Select(p => $"{Path.GetRelativePath(root, p.Catalog)} wasn't compared with the build"),
            .. scriptless.Select(p => $"{p.Key}'s script rules didn't run"),
        ];
        if (distinct.Count == 0 && broken.Count == 0 && incomplete.Count == 0)
        {
            await output.WriteLineAsync($"No LEVEE findings in {projects.Count} projects.");
            await output.WriteLineAsync($"Not green: {string.Join("; ", contract)}.");
            return 1;
        }
        if (distinct.Count == 0)
        {
            await output.WriteLineAsync($"No LEVEE findings in the {projects.Count - broken.Count - incomplete.Count} projects analyzed in full.");
        }
        else
        {
            var open = distinct.Where(f => f.Suppressed is null).ToList();
            var debt = distinct.Where(f => f.Suppressed is not null).ToList();
            await WriteAsync(open, root, output);
            if (debt.Count > 0)
            {
                await output.WriteLineAsync($"Suppressed ({debt.Count}): each still breaks its rule. Fix: change the code to follow it; "
                    + "where Levee has no way to express what the code needs, that's a gap in Levee to report, not a suppression to keep.");
                await WriteAsync(debt, root, output);
            }
            await output.WriteLineAsync($"{open.Count} findings and {debt.Count} suppressed in {distinct.Select(f => f.Project).Distinct().Count()} of {projects.Count} projects.");
        }
        if (!compiled && broken.Count == 0)
        {
            await output.WriteLineAsync("A project failed the generator's rules, so the projects that reference it couldn't compile past it: their own findings show once those are fixed.");
        }
        // An agent reads the last line as the verdict: a suppression is a rule still broken, so it's never "done".
        List<string> why = [];
        var typed = distinct.Count(f => TypeScript(f.Rule));
        if (distinct.Count > typed)
        {
            why.Add($"{distinct.Count - typed} rule{(distinct.Count - typed == 1 ? " is" : "s are")} still broken");
        }
        if (typed > 0)
        {
            why.Add($"a web's TypeScript has {typed} error{(typed == 1 ? "" : "s")}");
        }
        if (broken.Count > 0)
        {
            why.Add($"{broken.Count} project{(broken.Count == 1 ? " doesn't" : "s don't")} compile");
        }
        if (incomplete.Count > 0)
        {
            why.Add($"analysis of {string.Join(", ", incomplete.Select(p => p.Key))} is incomplete");
        }
        await output.WriteLineAsync($"Not on Levee yet: {string.Join("; ", why.Concat(contract))}. The app is on Levee when this check is green.");
        return 1;
    }

    /// <summary>
    /// Runs each project once the projects it references are done, at most <paramref name="parallel"/> at once. An analyzed
    /// build rewrites its outputs (the apphost is deleted and made again), and a project referencing it copies those: built
    /// side by side, the copy finds nothing there (MSB3030) and the check comes back incomplete. Two projects referencing one
    /// with static web assets (the app's shared Web project) never run at once: each one's build writes that project's asset
    /// cache (rpswa.dswa.cache.json), even with --no-dependencies, and the second finds it held by the first.
    /// </summary>
    internal static async Task InOrderAsync(IReadOnlyList<string> projects, int parallel, Func<string, Task> run)
    {
        var references = projects.ToDictionary(p => p, p => ReferencesOf(p).Where(projects.Contains).ToList(), StringComparer.Ordinal);
        var assets = references.Values.SelectMany(r => r).Distinct(StringComparer.Ordinal).Where(StaticWebAssets)
            .ToDictionary(p => p, _ => new SemaphoreSlim(1), StringComparer.Ordinal);
        using var slots = new SemaphoreSlim(parallel);
        var started = new Dictionary<string, Task>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        // Every task is made here, before any is awaited, so these are only ever touched from this thread. A cycle (a
        // reference under a condition that's off) ends where it closes.
        Task Start(string project) =>
            started.TryGetValue(project, out var task) ? task : !visited.Add(project) ? Task.CompletedTask : started[project] = RunAsync(project);
        async Task RunAsync(string project)
        {
            await Task.WhenAll(references[project].Select(Start).ToList());
            // Taken in one order, and before a slot, so no two wait on each other and none holds a slot while it waits.
            var held = references[project].Where(assets.ContainsKey).Order(StringComparer.Ordinal).Select(p => assets[p]).ToList();
            foreach (var each in held)
            {
                await each.WaitAsync();
            }
            try
            {
                await slots.WaitAsync();
                try
                {
                    await run(project);
                }
                finally
                {
                    slots.Release();
                }
            }
            finally
            {
                held.ForEach(h => h.Release());
            }
        }
        try
        {
            await Task.WhenAll(projects.Select(Start).ToList());
        }
        finally
        {
            foreach (var each in assets.Values)
            {
                each.Dispose();
            }
        }
    }

    /// <summary>Whether a project's SDK gives it static web assets, which a project referencing it builds into that project's obj.</summary>
    private static bool StaticWebAssets(string project) =>
        System.Xml.Linq.XDocument.Load(project).Root?.Attribute("Sdk")?.Value is "Microsoft.NET.Sdk.Razor" or "Microsoft.NET.Sdk.Web" or "Microsoft.NET.Sdk.BlazorWebAssembly";

    // Read from the file, not evaluated: a reference an import adds isn't ordered, and one under a condition that's off is.
    private static IEnumerable<string> ReferencesOf(string project) =>
        System.Xml.Linq.XDocument.Load(project).Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .Select(include => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include.Replace('\\', Path.DirectorySeparatorChar))));

    private const string Uncompiled = "The build didn't compile: once it does, check compares them.";

    /// <summary>
    /// Every project of the solution that publishes its catalog, against what its build serves: read from the outputs the
    /// pass without analyzers just wrote, so only once that compiled.
    /// </summary>
    private static async Task<List<Published>> PublishedAsync(List<string> projects, bool compiled, CancellationToken ct)
    {
        var published = new List<Published>();
        foreach (var project in projects.Where(p => File.Exists(CatalogFile.Beside(p))).Order(StringComparer.Ordinal))
        {
            var catalog = CatalogFile.Beside(project);
            if (!compiled)
            {
                published.Add(new(project, catalog, [], Uncompiled));
                continue;
            }
            // One catalog that can't be read (edited by hand, built by another Levee) is named, not the end of every finding.
            try
            {
                var built = CatalogCommand.Read(await CatalogCommand.BuildAsync(project, noBuild: true, ct, Apart));
                published.Add(new(project, catalog, CatalogDiff.Of(await File.ReadAllTextAsync(catalog, ct), catalog, built)));
            }
            catch (CliException e)
            {
                published.Add(new(project, catalog, [], e.Message));
            }
        }
        return published;
    }

    private static string Unanalyzed(IReadOnlyList<string> errors) =>
        "Its analyzed build failed on more than Levee's rules, so its findings aren't all here: "
        + (errors.Count == 0 ? "its build failed with no error in its output." : string.Join(Environment.NewLine, errors));

    /// <summary>
    /// The directory with every link on its way resolved: the compiler applies an .editorconfig's sections by the sources' real
    /// paths, so a build reached through a link (macOS's /tmp and /var) runs without them and passes what fails in the shell.
    /// </summary>
    internal static string RealPath(string directory)
    {
        var full = Path.GetFullPath(directory);
        var real = Path.GetPathRoot(full)!;
        foreach (var part in full[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, part);
            if (new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                real = RealPath(target.FullName);
            }
        }
        return real;
    }

    private static async Task WriteAsync(List<Finding> findings, string root, TextWriter output)
    {
        foreach (var rule in findings.GroupBy(f => f.Rule))
        {
            var hint = TypeScript(rule.Key) ? "" : $" (dotnet levee explain {rule.Key})";
            await output.WriteLineAsync($"{rule.Key} ({rule.Count()}){(TypeScript(rule.Key) ? ", a web's TypeScript (tsc --noEmit -p ui/tsconfig.json)" : hint)}");
            foreach (var f in rule)
            {
                var where = f.File is null ? "" : $"{Path.GetRelativePath(root, f.File)}{(f.Line is { } line ? $":{line}" : "")}: ";
                var message = hint.Length > 0 && f.Message.EndsWith(hint, StringComparison.Ordinal) ? f.Message[..^hint.Length] : f.Message;
                await output.WriteLineAsync(f.Suppressed is { } reason
                    ? $"  {f.Project}  {where}{message}{Environment.NewLine}      suppressed: {reason}"
                    : $"  {f.Project}  {where}{message}");
            }
        }
    }

    /// <summary>The LEVEE diagnostics a project's code silenced, from its SARIF 2.1 error log.</summary>
    internal static IEnumerable<Finding> Suppressed(string log, string project)
    {
        using var sarif = JsonDocument.Parse(File.ReadAllText(log));
        var found = new List<Finding>();
        foreach (var run in sarif.RootElement.GetProperty("runs").EnumerateArray())
        {
            if (!run.TryGetProperty("results", out var results))
            {
                continue;
            }
            foreach (var result in results.EnumerateArray())
            {
                var rule = result.GetProperty("ruleId").GetString()!;
                if (!rule.StartsWith("LEVEE", StringComparison.Ordinal)
                    || !result.TryGetProperty("suppressions", out var suppressions) || suppressions.GetArrayLength() == 0)
                {
                    continue;
                }
                string? file = null;
                int? line = null;
                if (result.TryGetProperty("locations", out var locations) && locations.GetArrayLength() > 0
                    && locations[0].TryGetProperty("physicalLocation", out var physical))
                {
                    file = physical.TryGetProperty("artifactLocation", out var artifact) && artifact.TryGetProperty("uri", out var uri)
                        ? new Uri(uri.GetString()!).LocalPath : null;
                    line = physical.TryGetProperty("region", out var region) && region.TryGetProperty("startLine", out var start) ? start.GetInt32() : null;
                }
                var suppression = suppressions[0];
                var reason = suppression.TryGetProperty("justification", out var justification) ? justification.GetString() : PragmaReason(file, line, rule);
                found.Add(new Finding(rule, project, file, line, result.GetProperty("message").GetProperty("text").GetString()!, reason ?? "(no reason)"));
            }
        }
        return found;
    }

    /// <summary>The reason beside the nearest <c>#pragma warning disable</c> of the rule above the line.</summary>
    private static string? PragmaReason(string? file, int? line, string rule)
    {
        if (file is null || line is not { } at || !File.Exists(file))
        {
            return null;
        }
        var lines = File.ReadAllLines(file);
        for (var i = Math.Min(at, lines.Length) - 1; i >= 0; i--)
        {
            var text = lines[i].Trim();
            if (text.StartsWith("#pragma warning disable", StringComparison.Ordinal) && text.Contains(rule, StringComparison.Ordinal))
            {
                var comment = text.IndexOf("//", StringComparison.Ordinal);
                return comment < 0 ? null : text[(comment + 2)..].Trim();
            }
        }
        return null;
    }

    /// <summary>
    /// Why a web's script rules didn't run in its build (Levee.Web's LeveeWebCheckScripts: no Node.js, or no packages to parse
    /// with), or null when they ran: a check that didn't hold them isn't green.
    /// </summary>
    internal static string? ScriptsUnchecked(string buildOutput) =>
        buildOutput.Split('\n').Select(line => ScriptsWarning().Match(line.Trim())).FirstOrDefault(m => m.Success)?.Groups["message"].Value;

    [GeneratedRegex(@"warning LeveeWebScripts: (?<message>.*?)" + Project)]
    private static partial Regex ScriptsWarning();

    private static bool TypeScript(string rule) => rule.StartsWith("TS", StringComparison.Ordinal);

    /// <summary>The LEVEE errors and a web's TypeScript errors in a build's output, one per diagnostic however often the build repeats it.</summary>
    internal static IEnumerable<Finding> Parse(string buildOutput) =>
        buildOutput.Split('\n')
            .Select(line => Diagnostic().Match(line.Trim()))
            .Where(m => m.Success)
            .Select(m => new Finding(
                m.Groups["rule"].Value,
                Path.GetFileNameWithoutExtension(m.Groups["project"].Value),
                m.Groups["file"].Value is { Length: > 0 } file && !file.StartsWith("CSC", StringComparison.Ordinal) ? file : null,
                m.Groups["line"].Success ? int.Parse(m.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture) : null,
                HelpLink().Replace(m.Groups["message"].Value, "").Trim()))
            .Distinct();

    // The compiler adds each rule's help link to its message; the rule's explain hint already names where the long form is.
    [GeneratedRegex(@"\s*\(https?://[^\s)]+\)\s*$")]
    private static partial Regex HelpLink();

    /// <summary>The projects a build failed with errors other than Levee's.</summary>
    internal static List<string> Broken(string buildOutput) =>
        [.. buildOutput.Split('\n')
            .Select(line => OtherError().Match(line.Trim()))
            .Where(m => m.Success)
            .Select(m => Path.GetFileNameWithoutExtension(m.Groups["project"].Value))
            .Distinct()
            .OrderBy(p => p, StringComparer.Ordinal)];

    /// <summary>
    /// Why a project's analyzed build failed, when it wasn't only Levee's rules: its other errors, each once however many of its
    /// target frameworks report it. Null when every rule ran: a build that failed on LEVEE errors alone is a complete analysis.
    /// </summary>
    internal static IReadOnlyList<string>? Unfinished(bool succeeded, string buildOutput)
    {
        if (succeeded)
        {
            return null;
        }
        List<string> errors = [.. buildOutput.Split('\n')
            .Select(line => line.Trim())
            .Where(line => AnyError().IsMatch(line) && !Diagnostic().IsMatch(line))
            .Select(line => ProjectSuffix().Replace(line, ""))
            .Distinct()];
        return errors.Count > 0 || !Parse(buildOutput).Any() ? errors : null;
    }

    // A multi-target project's diagnostics name it with the target they came from: [App.csproj::TargetFramework=net10.0].
    private const string Project = @"\s*\[(?<project>[^\]]+?\.csproj)(?:::[^\]]*)?\]$";

    [GeneratedRegex(@"\berror (?!LEVEE|TS\d)[A-Z]+\d+:.*?" + Project)]
    private static partial Regex OtherError();

    // A web's TypeScript errors (Levee.Web's LeveeWebCheckTypes) are findings beside Levee's: the web's scripts are the app's code.
    [GeneratedRegex(@"^(?:(?<file>[^:(]+(?::[^:(]+)?)(?:\((?<line>\d+),\d+\))?\s*:\s*)?error (?<rule>LEVEE\d+|TS\d+): (?<message>.*?)" + Project)]
    private static partial Regex Diagnostic();

    // MSBuild's canonical error, with or without a code: "file(1,2): error CA1822:", "CSC : error CS0006:", "error MSB1009:".
    [GeneratedRegex(@"(?:^|\)\s*:\s*|\s:\s)error(?:\s+[A-Za-z]+\d+)?\s*:")]
    private static partial Regex AnyError();

    [GeneratedRegex(Project)]
    private static partial Regex ProjectSuffix();

    private static Task<(bool Ok, string Output)> DotnetAsync(CancellationToken ct, params string[] arguments) =>
        DotnetAsync(new Dictionary<string, string>(), ct, arguments);

    /// <summary>
    /// Where check's builds put what they make, apart from a running <c>dotnet levee dev</c>'s watches, which build the same
    /// projects into bin and obj and hold files there while they do: bin/levee-check and obj/levee-check, restored there too.
    /// The SDK keeps only the base paths it's given out of a project's items, so the usual bin and obj are kept out by hand.
    /// </summary>
    internal static readonly string[] Apart =
        ["-p:BaseOutputPath=bin/levee-check/", "-p:BaseIntermediateOutputPath=obj/levee-check/", "-p:DefaultItemExcludesInProjectFolder=\"bin/**;obj/**\""];

    private static async Task<(bool Ok, string Output)> DotnetAsync(IReadOnlyDictionary<string, string> environment, CancellationToken ct, params string[] arguments)
    {
        var ran = await Child.RunAsync(Child.Dotnet([.. arguments, .. Child.NoBuildServers, .. Apart], environment: environment), Child.Build, ct);
        return (ran.Code == 0, ran.Said);
    }
}
