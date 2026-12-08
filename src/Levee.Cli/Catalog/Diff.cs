using System.Text.Json;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee diff</c>: a project's build against the catalog published beside it. Any change the file doesn't record
/// fails, as a public API change does until it's recorded: one left out would hide the next, which the file would no longer
/// see as a change. Each that strands a client or a queued job is named with its fix. Recording it, in the same change, is
/// the deliberate act; there's no flag to pass it otherwise.
/// </summary>
[Brief("A change to an operation clients or queued jobs were built against",
    Shape = "Keep the old shape beside the new rather than strand them (a member added with a default, a new operation beside the one it replaces). `dotnet levee diff` (and `check`) fails on every change catalog.json doesn't record, naming each stranding a client, queued job or kept answer, with its fix; record the change with `dotnet levee catalog --write`, in the same change, where it's reviewed; branches made in parallel merge it by entry with `dotnet levee catalog merge` as git's driver.",
    Doc = "docs/clients.md#What strands whom")]
internal static class Diff
{
    public const string Command = "diff";

    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        var named = args.Count > 0;
        var solution = named ? null : Files.Solution(Files.AppRoot(workingDirectory));
        var project = named ? Path.GetFullPath(args.Positional(0, "the project"), workingDirectory)
            : Files.OneProjectOf(Path.GetDirectoryName(solution)!, "Host", "name the one to compare: dotnet levee diff <its .csproj>");
        if (!project.EndsWith(".csproj", StringComparison.Ordinal) || !File.Exists(project))
        {
            throw new CliException($"{project} isn't a project, and diff compares a project's build with the {CatalogFile.Name} beside it. Fix: name its .csproj.");
        }
        var write = WriteCommand(named ? Path.GetRelativePath(workingDirectory, project) : null);
        var published = CatalogFile.Beside(project);
        if (!File.Exists(published))
        {
            throw new CliException($"There's no {published}, so nothing is published to compare with. Fix: {write}, and commit it.");
        }
        var built = await CatalogCommand.ReadProjectAsync(project, args.Flag("no-build"), ct, solution: solution);
        var changes = CatalogDiff.Of(await File.ReadAllTextAsync(published, ct), published, built);
        if (args.Flag("json"))
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(changes, LeveeJson.Options));
        }
        else
        {
            await WriteAsync(changes, Path.GetRelativePath(workingDirectory, published), write, output);
        }
        return changes.Count == 0 ? 0 : 1;
    }

    /// <summary>The command that records a project's catalog: the default Host's needs no project named.</summary>
    internal static string WriteCommand(string? project) => project is null ? "dotnet levee catalog --write" : $"dotnet levee catalog {project} --write";

    internal static async Task WriteAsync(IReadOnlyList<CatalogChange> changes, string published, string write, TextWriter output)
    {
        if (changes.Count == 0)
        {
            await output.WriteLineAsync($"{published} records the catalog the build serves.");
            return;
        }
        var breaking = changes.Where(c => c.Breaking).ToList();
        await output.WriteLineAsync($"{published} doesn't record {Count(changes.Count)} the build makes{(breaking.Count == 0 ? "" : $", {breaking.Count} of them breaking")}.");
        if (breaking.Count > 0)
        {
            await output.WriteLineAsync($"Breaking: each strands a client built on {published}, a job queued before this deploys, or an answer the platform kept.");
            foreach (var change in breaking)
            {
                await output.WriteLineAsync($"  {Line(change)}");
            }
        }
        var untested = changes.Where(c => c.Untested).ToList();
        if (untested.Count > 0)
        {
            await output.WriteLineAsync("No longer asserted: a test asserted each, and none does now, so what it held is held by nothing.");
            foreach (var change in untested)
            {
                await output.WriteLineAsync($"  {Line(change)}");
            }
        }
        if (breaking.Count + untested.Count < changes.Count)
        {
            await output.WriteLineAsync("Not breaking:");
            foreach (var change in changes.Where(c => !c.Breaking && !c.Untested))
            {
                await output.WriteLineAsync($"  {Line(change)}");
            }
        }
        await output.WriteLineAsync((breaking.Count, untested.Count) switch
        {
            ( > 0, 0) => $"Fix: keep what each breaking change strands, as its Fix says. To strand it on purpose, and for the rest, {write} records the build's catalog, committed with the change, where its diff is reviewed.",
            (0, > 0) => $"Fix: assert again what no test asserts now, as each Fix says. To drop it on purpose, and for the rest, {write} records the build's catalog, committed with the change, where its diff is reviewed.",
            ( > 0, > 0) => $"Fix: keep what each breaking change strands, and assert again what no test asserts now, as each Fix says. To do either on purpose, and for the rest, {write} records the build's catalog, committed with the change, where its diff is reviewed.",
            _ => $"Fix: {write} records the build's catalog, committed with the change, where its diff is reviewed.",
        });
    }

    internal static string Count(int changes) => changes == 1 ? "1 change" : $"{changes} changes";

    internal static string Line(CatalogChange change) =>
        change.Event is not null ? $"event '{change.Event}': {change.Message}"
        : change.Process is not null ? $"process {change.Process}: {change.Message}"
        : change.Operation is null ? change.Message
        : $"{change.Operation}: {change.Message}";
}
