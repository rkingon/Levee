using System.Diagnostics;

namespace Levee.Web.Tests;

/// <summary>A command the tests run (node, pnpm, dotnet), its output kept for the failure it explains.</summary>
internal static class NodeRun
{
    /// <summary>Why the tests that need Node can't run here, or null when they can.</summary>
    public static string? Missing { get; } = Probe();

    /// <summary>Why the tests that install a web's packages can't (pnpm's, or corepack's to run it), or null when they can.</summary>
    public static string? PnpmMissing { get; } = Missing
        ?? (Vite.PackageManager.Runs("pnpm") || Vite.PackageManager.Runs("corepack") ? null : "neither pnpm nor corepack, which provides it, is on the PATH");

    public static async Task<(int Exit, string Output)> RunAsync(string file, IEnumerable<string> arguments, string directory, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo(OperatingSystem.IsWindows() && file != "node" && file != "dotnet" ? "cmd.exe" : file)
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        if (info.FileName == "cmd.exe")
        {
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add(file);
        }
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        info.Environment["NO_COLOR"] = "1";
        // No MSBuild node or compiler server a build starts outlives it: one inherits the output, and the read below waits
        // until it idles out (15 minutes).
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["UseSharedCompilation"] = "false";
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[key] = value;
        }
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await output + await error);
    }

    private static string? Probe()
    {
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var version = Vite.Node.Parse(node.StandardOutput.ReadToEnd());
            node.WaitForExit();
            return version is null ? "node --version said no version" : Vite.Node.Supports(version) ? null : $"Node.js {version} is older than Vite runs on";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "Node.js isn't on the PATH";
        }
    }
}
