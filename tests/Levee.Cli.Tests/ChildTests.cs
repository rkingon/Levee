using System.Diagnostics;

namespace Levee.Cli.Tests;

public sealed class ChildTests
{
    [Fact(Timeout = 60_000)]
    public async Task A_child_past_its_time_fails_the_command_naming_it_and_what_it_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");

        var failed = await Assert.ThrowsAsync<CliException>(() =>
            Child.RunAsync(new ProcessStartInfo("sh", ["-c", "echo restoring; sleep 30"]), TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken));

        Assert.StartsWith("sh -c echo restoring; sleep 30 didn't finish within 00:00:00.5000000 (it was still running), and was killed. What it said:\nrestoring\nFix: ",
            failed.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_cancelled_child_is_killed_and_the_cancellation_says_what_it_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pid = 0;

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Child.RunAsync(new ProcessStartInfo("sh", ["-c", "echo restoring; exec sleep 30"]), TimeSpan.FromMinutes(1), cancel.Token,
                output: _ => cancel.Cancel(), started: id => pid = id));

        Assert.StartsWith("sh -c echo restoring; exec sleep 30 was cancelled (it was still running), and was killed. What it said:\nrestoring", cancelled.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid));
    }

    [Fact(Timeout = 60_000)]
    public async Task A_commands_build_runs_under_its_callers_cancellation_and_starts_no_build_server()
    {
        var dir = Directory.CreateTempSubdirectory("levee-child-");
        try
        {
            var project = Path.Combine(dir.FullName, "App.Host.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestContext.Current.CancellationToken);
            using var cancel = new CancellationTokenSource();
            await cancel.CancelAsync();

            var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Cli.RunAsync(["catalog", project], TextWriter.Null, TextWriter.Null, dir.FullName, ct: cancel.Token));

            Assert.Contains($" build {project} -t:Build -nodeReuse:false --disable-build-servers ", cancelled.Message, StringComparison.Ordinal);
            Assert.Contains(" was cancelled ", cancelled.Message, StringComparison.Ordinal);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
