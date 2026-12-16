using System.Diagnostics;

namespace Levee.Cli;

/// <summary>
/// What a change does to the app's architecture, as markdown for its pull request: <c>dotnet levee diagram diff</c> compares
/// two models written by <c>diagram --json</c>; <c>diagram --diff REF</c> builds the Host as it was at a git ref, in a
/// checkout of its own, and compares it with the working tree's.
/// </summary>
internal static class DiagramDiff
{
    /// <summary>How long removing the base's checkout may take once the command is done or stopped.</summary>
    private static readonly TimeSpan Cleanup = TimeSpan.FromMinutes(1);

    public static async Task<int> FilesAsync(Args args, string workingDirectory, TextWriter output)
    {
        // The first positional is the command's own word, diff.
        if (args.Count != 3 || args.Named.Any())
        {
            throw new CliException("diagram diff compares two models, and takes nothing else. Fix: dotnet levee diagram diff <BASE.json> <HEAD.json>, "
                + "each written by dotnet levee diagram --json.");
        }
        var (@base, head) = (args.Positional(1, "the base model"), args.Positional(2, "the head model"));
        await output.WriteAsync(ArchDiff.Markdown(Read(@base, workingDirectory), Read(head, workingDirectory), @base, head));
        return 0;
    }

    private static ArchModel Read(string file, string workingDirectory)
    {
        var path = Path.GetFullPath(file, workingDirectory);
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"{file} can't be read: {e.Message} Fix: write it: dotnet levee diagram --json > {file}");
        }
        return ArchModelJson.Parse(text, file);
    }

    /// <summary>
    /// The Host's model at <paramref name="reference"/> against the working tree's. The ref is checked before anything is
    /// built; the working tree is built first, so the change's own build fails before the base's is started.
    /// </summary>
    public static async Task<int> AgainstAsync(Args args, string reference, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var host = args.Count > 0 ? args.Positional(0, "the host") : null;
        var project = ArchModelReader.Project(host, workingDirectory)
            ?? throw new CliException($"--diff builds the Host as it was at {reference}, so it needs the Host's project, not a build. Fix: name its .csproj, "
                + "or compare two models: dotnet levee diagram diff <BASE.json> <HEAD.json>.");
        var projectDirectory = Path.GetDirectoryName(project)!;
        var root = (await GitAsync(projectDirectory, ct, "rev-parse", "--show-toplevel")
            ?? throw new CliException($"{Path.GetFileName(project)} isn't in a git repository, so there's no {reference} to compare with. "
                + "Fix: compare two models: dotnet levee diagram diff <BASE.json> <HEAD.json>.")).Trim();
        // Relative to the root as git sees it: a symlinked path (macOS's /var) would otherwise climb out of it.
        var prefix = (await GitAsync(projectDirectory, ct, "rev-parse", "--show-prefix"))?.Trim() ?? "";
        var commit = (await GitAsync(root, ct, "rev-parse", "--verify", "--quiet", "--end-of-options", $"{reference}^{{commit}}")
            ?? throw new CliException($"git doesn't know {reference} here. Fix: fetch it (git fetch origin {reference}); a CI checkout needs the history "
                + "it names (actions/checkout's fetch-depth: 0).")).Trim();

        // Each side built from the Host's own directory in its checkout, so both use the SDK the checkout names, not the caller's.
        var head = await ArchModelReader.ReadAsync(project, projectDirectory, args.Flag("no-build"), ct);
        var owned = Directory.CreateTempSubdirectory("levee-diagram-").FullName;
        var checkout = Path.Combine(owned, "base");
        ArchModel @base;
        try
        {
            if (await GitAsync(root, ct, "worktree", "add", "--detach", "--quiet", checkout, commit) is null)
            {
                throw new CliException($"git couldn't check {reference} out into {checkout}. Fix: git worktree add --detach {checkout} {commit} says why.");
            }
            // Its path as git resolved it: a temp folder reached through a link (macOS's /var) would have MSBuild see one project by two paths.
            var checkedOut = (await GitAsync(checkout, ct, "rev-parse", "--show-toplevel"))?.Trim() ?? checkout;
            var baseProject = Path.Combine(checkedOut, prefix, Path.GetFileName(project));
            if (!File.Exists(baseProject))
            {
                throw new CliException($"There's no {prefix}{Path.GetFileName(project)} at {reference}, so nothing to build there. Fix: compare the model "
                    + $"each revision's Host writes: dotnet levee diagram <its .csproj> --json at each, then dotnet levee diagram diff <BASE.json> <HEAD.json>.");
            }
            @base = await ArchModelReader.ReadAsync(baseProject, Path.GetDirectoryName(baseProject)!, noBuild: false, ct);
        }
        finally
        {
            await RemoveAsync(root, owned, checkout, error);
        }
        await output.WriteAsync(ArchDiff.Markdown(@base, head, $"{reference} ({commit[..Math.Min(12, commit.Length)]})", "the working tree"));
        return 0;
    }

    /// <summary>
    /// The base's checkout, and nothing else of the repository's: never a prune, which would drop another checkout's
    /// registration. What can't be removed is said, with how, after the command's own outcome.
    /// </summary>
    private static async Task RemoveAsync(string root, string owned, string checkout, TextWriter error)
    {
        if (Directory.Exists(checkout))
        {
            string? removed;
            try
            {
                using var limit = new CancellationTokenSource(Cleanup);
                removed = await GitAsync(root, limit.Token, "worktree", "remove", "--force", checkout);
            }
            catch (Exception e) when (e is CliException or OperationCanceledException)
            {
                removed = null;
            }
            if (removed is null)
            {
                // Left in place: git removes a checkout it still has registered only while the checkout is there.
                await error.WriteLineAsync($"The base's checkout at {checkout} couldn't be removed. Fix: git -C {root} worktree remove --force {checkout}");
                return;
            }
        }
        try
        {
            Directory.Delete(owned, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"{owned} couldn't be removed ({e.Message}). Fix: delete it.");
        }
    }

    /// <summary>What git printed, or null where it failed.</summary>
    private static async Task<string?> GitAsync(string directory, CancellationToken ct, params string[] args)
    {
        var start = Child.Unhanded(new ProcessStartInfo("git") { WorkingDirectory = directory });
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        try
        {
            var ran = await Child.RunAsync(start, Child.Evaluate, ct);
            return ran.Code == 0 ? ran.Output : null;
        }
        catch (CliException e) when (e.Message.StartsWith("Couldn't run", StringComparison.Ordinal))
        {
            throw new CliException("--diff reads the base from git, and git couldn't be run. Fix: put git on PATH.");
        }
    }
}
