using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>A child process run to its end, or killed with everything it started when the run is cancelled.</summary>
internal static class Processes
{
    public static async Task<(int Code, string Output)> RunAsync(ProcessStartInfo start, CancellationToken ct, Action<int>? started = null)
    {
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using var process = Process.Start(start)!;
        started?.Invoke(process.Id);
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Its build servers and test hosts would outlive the directory the caller deletes next.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        return (process.ExitCode, await output + await errors);
    }

    public static Task<(int Code, string Output)> DotnetAsync(string workingDirectory, IEnumerable<string> args, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }
        return RunAsync(start, ct);
    }
}

public sealed class ProcessesTests
{
    [Fact]
    public async Task A_cancelled_run_leaves_nothing_running()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep is a Unix command.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pid = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Processes.RunAsync(new ProcessStartInfo("sleep", "30"), cancel.Token,
            started: id => { pid = id; cancel.CancelAfter(TimeSpan.FromMilliseconds(200)); }));

        Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid));
    }
}
