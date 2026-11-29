using System.Diagnostics;

namespace Levee.Web.Tests;

/// <summary>A command the tests run (node, npm, dotnet), its output kept for the failure it explains.</summary>
internal static class NodeRun
{
    /// <summary>Why the tests that need Node can't run here, or null when they can.</summary>
    public static string? Missing { get; } = Probe();

    public static async Task<(int Exit, string Output)> RunAsync(string file, IEnumerable<string> arguments, string directory, CancellationToken ct)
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
