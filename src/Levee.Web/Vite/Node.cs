using System.Diagnostics;
using System.Globalization;

namespace Levee.Web.Vite;

/// <summary>The web's Vite project as Node sees it: which package manager its lockfile is, and the command that installs from it.</summary>
internal sealed record PackageManager(string Name, string Lockfile, IReadOnlyList<string> Install)
{
    /// <summary>The lockfile's: pnpm's or yarn's when theirs is there, npm's otherwise.</summary>
    public static PackageManager Of(string ui) =>
        File.Exists(Path.Combine(ui, "pnpm-lock.yaml")) ? new("pnpm", "pnpm-lock.yaml", ["install", "--frozen-lockfile"])
        : File.Exists(Path.Combine(ui, "yarn.lock")) ? new("yarn", "yarn.lock", ["install", "--frozen-lockfile"])
        : File.Exists(Path.Combine(ui, "package-lock.json")) ? new("npm", "package-lock.json", ["ci"])
        : new("npm", "package-lock.json", ["install"]);
}

internal static class Node
{
    /// <summary>The oldest Node.js each line Vite runs on: 20.19 and 22.12, then any later line.</summary>
    public static bool Supports(Version version) =>
        version.Major switch
        {
            20 => version >= new Version(20, 19),
            22 => version >= new Version(22, 12),
            > 22 => true,
            _ => false,
        };

    /// <summary><c>node --version</c>'s answer (<c>v22.17.0</c>), or null for one that isn't a version.</summary>
    public static Version? Parse(string answer) =>
        Version.TryParse(answer.Trim().TrimStart('v'), out var version) ? version : null;

    /// <summary>Node's version, or why it couldn't be asked: a startup check's message.</summary>
    public static async Task<(Version? Version, string? Problem)> VersionAsync(CancellationToken ct)
    {
        string answer;
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            answer = await node.StandardOutput.ReadToEndAsync(ct);
            await node.WaitForExitAsync(ct);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (null, WebChecks.NodeMissing.Format(Environment.GetEnvironmentVariable("PATH") ?? ""));
        }
        var version = Parse(answer);
        return version is null ? (null, WebChecks.NodeMissing.Format(Environment.GetEnvironmentVariable("PATH") ?? ""))
            : Supports(version) ? (version, null)
            : (version, WebChecks.NodeTooOld.Format(version.ToString(3)));
    }

    /// <summary>A command as the platform runs it: a package manager's shim is a script on Windows, which only the shell runs.</summary>
    public static ProcessStartInfo Command(string file, IEnumerable<string> arguments, string directory)
    {
        var info = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() && file != "node" ? "cmd.exe" : file,
            WorkingDirectory = directory,
            // Not the terminal's: Vite's keyboard shortcuts would compete with dotnet watch's.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (OperatingSystem.IsWindows() && file != "node")
        {
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add(file);
        }
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        info.Environment["NO_COLOR"] = "1";
        info.Environment["FORCE_COLOR"] = "0";
        return info;
    }

    public static string Describe(int exitCode) => exitCode.ToString(CultureInfo.InvariantCulture);
}
