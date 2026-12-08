using System.Diagnostics;
using Catalog = Levee.Cli.CatalogCommand.CatalogView;
using OperationTested = Levee.Cli.CatalogCommand.OperationTested;
using TestedView = Levee.Cli.CatalogCommand.TestedView;
using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee catalog merge</c>: git's merge driver for <c>catalog.json</c>. Two changes that each add an operation
/// between the same neighbours conflict as lines and not as a catalog, so it's merged entry by entry, stopping only where
/// the two sides can't both be kept. What the files don't show, the merged build does: <c>check</c> on the merged result.
/// </summary>
internal static class CatalogMerge
{
    public const string Driver = "levee-catalog";

    /// <summary>What a clone runs once: git takes no merge driver from the repository, since one runs code.</summary>
    public const string Setup = $"git config merge.{Driver}.driver \"dotnet levee catalog merge %O %A %B %P\"";

    /// <summary>git's <c>%O %A %B %P</c>: the merge is written over ours, and only exit 0 is one git takes.</summary>
    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        if (args.Count is < 4 or > 5)
        {
            throw new CliException($"catalog merge takes the base, ours, theirs and the path, as git hands a merge driver them. Fix: {Setup}");
        }
        var (@base, ours, theirs) = (Full(args.Positional(1, "the base")), Full(args.Positional(2, "ours")), Full(args.Positional(3, "theirs")));
        var path = args.Count > 4 ? args.Positional(4, "the path") : CatalogFile.Name;
        Catalog[] read;
        try
        {
            var was = await File.ReadAllTextAsync(@base, ct);
            read =
            [
                // Empty where both sides added the file.
                was.Length == 0 ? new Catalog([]) : CatalogFile.Parse(was, path),
                CatalogFile.Parse(await File.ReadAllTextAsync(ours, ct), path),
                CatalogFile.Parse(await File.ReadAllTextAsync(theirs, ct), path),
            ];
        }
        catch (CliException)
        {
            // Not a catalog this tool writes (another catalog.json, another Levee's format): merged as git would without the driver.
            return await LinesAsync(@base, ours, theirs, path, output, ct);
        }
        var (merged, conflicts) = Merge(read[0], read[1], read[2]);
        if (merged is not null)
        {
            CatalogFile.Write(ours, merged);
            return 0;
        }
        var project = Path.GetDirectoryName(path) is { Length: > 0 } directory ? directory : ".";
        await output.WriteLineAsync($"{path}: both sides changed {string.Join(", ", conflicts)}, so it's left unmerged, as git merges its lines.");
        await output.WriteLineAsync($"Fix: merge the code, then take either side (git checkout --theirs -- {Shell.Quote(path)}, at the repository's root), write the merged "
            + $"build's catalog over it from its project's directory (cd {Shell.Quote(project)} && dotnet levee catalog . --write), review what it says it records, and git add it.");
        // A line merge that happens to be clean is still two changes to one entry, which only the build can settle.
        return await LinesAsync(@base, ours, theirs, path, output, ct) == Failed ? Failed : 1;

        string Full(string file) => Path.GetFullPath(file, workingDirectory);
    }

    /// <summary>
    /// <paramref name="ours"/> and <paramref name="theirs"/> merged over <paramref name="base"/> by entry, written in the build's
    /// order; or null and what both changed differently.
    /// </summary>
    public static (Catalog? Merged, IReadOnlyList<string> Conflicts) Merge(Catalog @base, Catalog ours, Catalog theirs)
    {
        var conflicts = new List<string>();
        // Every operation carries the one set the build's refusals are, so the set merges once, apart from each operation.
        var refusals = Refusals(@base, ours, theirs, conflicts);
        List<View> operations = [.. Entries(Apart(@base), Apart(ours), Apart(theirs), o => o.Name, n => n, conflicts).Select(o => o with { Refusals = refusals })];
        var events = Entries(@base.Events, ours.Events, theirs.Events, e => e.Name, n => $"the event {n}", conflicts);
        var processes = Entries(@base.Processes, ours.Processes, theirs.Processes, p => p.Name, n => $"the process {n}", conflicts);
        var merged = new Catalog(operations, events) { Processes = processes };
        merged = merged with { Tested = Tested(@base, ours, theirs, merged, conflicts) };
        conflicts.AddRange(Described(@base, ours, theirs, merged));
        return conflicts.Count > 0 ? (null, conflicts) : (merged, []);
    }

    /// <summary>
    /// The base's set less what either side removed, and what either added. A side with no operations says nothing of it,
    /// and one whose operations differ in it isn't a catalog the build wrote.
    /// </summary>
    private static List<string> Refusals(Catalog @base, Catalog ours, Catalog theirs, List<string> conflicts)
    {
        var sets = new[] { @base, ours, theirs }.Select(c => c.Operations.Select(o => o.Refusals.Order(StringComparer.Ordinal).ToList())
            .DistinctBy(r => string.Join('\n', r), StringComparer.Ordinal).ToList()).ToList();
        if (sets.Any(s => s.Count > 1))
        {
            conflicts.Add("the refusals every operation shares");
            return [];
        }
        var (was, mineSet, otherSet) = (sets[0].SingleOrDefault(), sets[1].SingleOrDefault(), sets[2].SingleOrDefault());
        if (was is null)
        {
            if (mineSet is not null && otherSet is not null && !mineSet.SequenceEqual(otherSet, StringComparer.Ordinal))
            {
                conflicts.Add("the refusals every operation shares");
            }
            return mineSet ?? otherSet ?? [];
        }
        var (mine, other) = (mineSet ?? was, otherSet ?? was);
        return [.. was.Where(r => mine.Contains(r, StringComparer.Ordinal) && other.Contains(r, StringComparer.Ordinal))
            .Union(mine.Except(was, StringComparer.Ordinal), StringComparer.Ordinal)
            .Union(other.Except(was, StringComparer.Ordinal), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    private static List<View> Apart(Catalog catalog) => [.. catalog.Operations.Select(o => o with { Refusals = [] })];

    /// <summary>
    /// What's tested, where the merge publishes it, kept as the build keeps it: an assertion counts for an operation of its
    /// name and type, and for a code it declares.
    /// </summary>
    private static TestedView? Tested(Catalog @base, Catalog ours, Catalog theirs, Catalog merged, List<string> conflicts)
    {
        var (was, mine, other) = (@base.Tested, ours.Tested, theirs.Tested);
        if (was is not null && (mine is null || other is null))
        {
            // One side stopped publishing it: it goes, so long as the other left it as it was.
            if (CatalogFile.Text(mine ?? other) is var kept && kept.Length > 0 && kept != CatalogFile.Text(was))
            {
                conflicts.Add("what's tested (one side stopped publishing it, and the other changed it)");
            }
            return null;
        }
        if (mine is null && other is null)
        {
            return null;
        }
        var tests = Keyed(Tests(@base), Tests(ours), Tests(theirs), n => $"what's tested of {n}", conflicts);
        var vendors = Keyed(Vendors(@base), Vendors(ours), Vendors(theirs), n => $"the statuses tested of {n}", conflicts);
        var declared = merged.Operations.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var counted = new SortedDictionary<string, OperationTested>(StringComparer.Ordinal);
        foreach (var (name, test) in tests)
        {
            // An assertion was made against its side's operation, and counts only where that's still the one of its name.
            if (declared.TryGetValue(name, out var op) && new[] { ours, theirs }.Any(side => CatalogFile.Text(Tests(side).GetValueOrDefault(name)) == CatalogFile.Text(test)
                    && side.Operations.FirstOrDefault(o => o.Name == name)?.Type == op.Type)
                && test with { Codes = [.. test.Codes.Where(c => op.Errors.Contains(c, StringComparer.Ordinal))] } is { } still
                && (still.Sent || still.Codes.Count > 0))
            {
                counted[name] = still;
            }
        }
        return new(counted, vendors);

        static IReadOnlyDictionary<string, OperationTested> Tests(Catalog c) => c.Tested?.Operations ?? new Dictionary<string, OperationTested>();
        static IReadOnlyDictionary<string, IReadOnlyList<int>> Vendors(Catalog c) => c.Tested?.Vendors ?? new Dictionary<string, IReadOnlyList<int>>();
    }

    /// <summary>
    /// Each type the base described one way that the merge describes two ways, where neither side did: one side changed it,
    /// and an entry from the other still carries it as it was. No build writes that; only the merged build's catalog can
    /// say what it is now. A type the base didn't have may be two of the same name (each Contracts project's own), so it's
    /// left to <c>check</c>.
    /// </summary>
    private static IEnumerable<string> Described(Catalog @base, Catalog ours, Catalog theirs, Catalog merged)
    {
        var shared = Descriptions(@base).Where(t => t.Value.Count == 1).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var (mine, other) = (Descriptions(ours), Descriptions(theirs));
        return Descriptions(merged)
            .Where(t => t.Value.Count > 1 && shared.Contains(t.Key) && mine.GetValueOrDefault(t.Key)?.Count <= 1 && other.GetValueOrDefault(t.Key)?.Count <= 1)
            .Select(t => $"the type {t.Key} (one side changed it, and an entry from the other carries it as it was)");

        static SortedDictionary<string, HashSet<string>> Descriptions(Catalog catalog)
        {
            var described = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (name, shape) in catalog.Operations.Select(o => o.Types).Concat(catalog.Events.Select(e => e.Types))
                .Concat(catalog.Processes.Select(p => p.Types)).SelectMany(t => t))
            {
                (described.TryGetValue(name, out var texts) ? texts : described[name] = new(StringComparer.Ordinal)).Add(CatalogFile.Text(shape));
            }
            return described;
        }
    }

    private static List<T> Entries<T>(IReadOnlyList<T> @base, IReadOnlyList<T> ours, IReadOnlyList<T> theirs, Func<T, string> key,
        Func<string, string> named, List<string> conflicts) where T : class =>
        [.. Keyed(@base.ToDictionary(key, StringComparer.Ordinal), ours.ToDictionary(key, StringComparer.Ordinal), theirs.ToDictionary(key, StringComparer.Ordinal),
            named, conflicts).Values];

    /// <summary>Each key's three-way merge, compared as the file writes it: a side that left it as it was takes the other's.</summary>
    private static SortedDictionary<string, T> Keyed<T>(IReadOnlyDictionary<string, T> @base, IReadOnlyDictionary<string, T> ours,
        IReadOnlyDictionary<string, T> theirs, Func<string, string> named, List<string> conflicts) where T : class
    {
        var merged = new SortedDictionary<string, T>(StringComparer.Ordinal);
        foreach (var name in ours.Keys.Union(theirs.Keys).Union(@base.Keys))
        {
            var (mine, other) = (ours.GetValueOrDefault(name), theirs.GetValueOrDefault(name));
            var (was, mineText, otherText) = (CatalogFile.Text(@base.GetValueOrDefault(name)), CatalogFile.Text(mine), CatalogFile.Text(other));
            T? kept;
            if (mineText == otherText || otherText == was)
            {
                kept = mine;
            }
            else if (mineText == was)
            {
                kept = other;
            }
            else
            {
                conflicts.Add(named(name));
                continue;
            }
            if (kept is not null)
            {
                merged[name] = kept;
            }
        }
        return merged;
    }

    /// <summary>Above 128, git takes the driver as having failed, not as having found a conflict.</summary>
    private const int Failed = 129;

    /// <summary>What git would have done without the driver: its line merge into <paramref name="ours"/>, markers and all.</summary>
    private static async Task<int> LinesAsync(string @base, string ours, string theirs, string path, TextWriter output, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git");
        foreach (var arg in new[] { "merge-file", "-L", $"{path} (ours)", "-L", $"{path} (base)", "-L", $"{path} (theirs)", ours, @base, theirs })
        {
            start.ArgumentList.Add(arg);
        }
        try
        {
            var ran = await Child.RunAsync(start, Child.Evaluate, ct);
            // Its conflicts, counted up to 127; past that, or negative, it failed.
            if (ran.Code is >= 0 and <= 127)
            {
                return ran.Code;
            }
            await output.WriteLineAsync($"git merge-file failed ({ran.Code}): {ran.Said.Trim()}");
        }
        catch (CliException e)
        {
            await output.WriteLineAsync(e.Message);
        }
        return Failed;
    }
}
