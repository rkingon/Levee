using System.ComponentModel;
using System.Diagnostics;

namespace Levee.Web.Vite;

/// <summary>
/// A web's packages as the app installs them: the manager its lockfile names, and where it installs, the lockfile's directory
/// (an app's webs are one pnpm workspace, its lockfile at the app's root). Shared with the CLI's <c>dev</c>, and mirrored by
/// <c>ui/packages.js</c> for the publish target.
/// </summary>
internal sealed record PackageManager(string Name, string Root, string Lockfile, bool Locked)
{
    public const string Pnpm = "pnpm";

    /// <summary>For a <c>pnpm</c> on the PATH that's corepack's, which would otherwise ask before downloading the pinned one.</summary>
    public static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>
    {
        ["COREPACK_ENABLE_DOWNLOAD_PROMPT"] = "0",
        ["NO_COLOR"] = "1",
    };

    private static readonly (string File, string Name)[] Lockfiles = [("pnpm-lock.yaml", Pnpm), ("package-lock.json", "npm"), ("yarn.lock", "yarn")];

    /// <summary>
    /// The nearest lockfile from <paramref name="ui"/> up to the app's root (the directory with its solution), so an app on
    /// npm or yarn keeps its manager; a pnpm workspace with no lockfile yet is pnpm's at its root, and nothing at all pnpm's in ui.
    /// </summary>
    public static PackageManager Of(string ui)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(ui)); dir is not null; dir = dir.Parent)
        {
            foreach (var (file, name) in Lockfiles)
            {
                if (File.Exists(Path.Combine(dir.FullName, file)))
                {
                    return new(name, dir.FullName, file, Locked: true);
                }
            }
            if (File.Exists(Path.Combine(dir.FullName, "pnpm-workspace.yaml")))
            {
                return new(Pnpm, dir.FullName, "pnpm-lock.yaml", Locked: false);
            }
            if (dir.Exists && (dir.EnumerateFiles("*.slnx").Any() || dir.EnumerateFiles("*.sln").Any()))
            {
                break;
            }
        }
        return new(Pnpm, Path.GetFullPath(ui), "pnpm-lock.yaml", Locked: false);
    }

    /// <summary>Development's: the lockfile brought up to date with what's declared (a web just added to the workspace), as one would by hand.</summary>
    public static IReadOnlyList<string> Install { get; } = ["install"];

    /// <summary>A publish's: exactly what the lockfile says, refused when it's behind.</summary>
    public IReadOnlyList<string> FrozenInstall => Name == "npm" ? ["ci"] : ["install", "--frozen-lockfile"];

    /// <summary>
    /// Vite's script as Node resolves it from the web's ui: its own node_modules first (pnpm links each package's there),
    /// then each directory above up to where it was installed (npm and yarn hoist a workspace's); null when it isn't installed.
    /// </summary>
    public string? Vite(string ui)
    {
        var root = Path.GetFullPath(Root);
        for (var dir = new DirectoryInfo(Path.GetFullPath(ui)); dir is not null; dir = dir.Parent)
        {
            var vite = Path.Combine(dir.FullName, "node_modules", "vite", "bin", "vite.js");
            if (File.Exists(vite))
            {
                return vite;
            }
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir.FullName), Path.TrimEndingDirectorySeparator(root), StringComparison.Ordinal))
            {
                break;
            }
        }
        return null;
    }

    /// <summary>
    /// The command that runs this manager: pnpm when it's on the PATH, corepack's otherwise (it ships with Node.js, and
    /// provides the pnpm the app's package.json pins); null when neither is there. npm and yarn are taken as they are.
    /// </summary>
    public IReadOnlyList<string>? Command(Func<string, bool> runs) =>
        Name != Pnpm ? [Name]
        : runs(Pnpm) ? [Pnpm]
        : runs("corepack") ? ["corepack", Pnpm]
        : null;

    /// <summary>Whether <paramref name="file"/> answers <c>--version</c>: a shim on Windows is a script, which only the shell runs.</summary>
    public static bool Runs(string file)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", ["/c", file, "--version"]) : new ProcessStartInfo(file, ["--version"]);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        foreach (var (key, value) in Variables)
        {
            start.Environment[key] = value;
        }
        try
        {
            using var process = Process.Start(start)!;
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(1)))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
