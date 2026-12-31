using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// A test's child process, through the CLI's own runner: a hang fails the test with what the process said, never stalls the run.
/// </summary>
internal static class Processes
{
    public static async Task<(int Code, string Output)> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct, Action<int>? started = null)
    {
        try
        {
            var ran = await Child.RunAsync(start, timeout, ct, started: started);
            return (ran.Code, ran.Said);
        }
        catch (CliException e)
        {
            Assert.Fail(e.Message);
            throw;
        }
    }

    /// <summary>
    /// Waits for <paramref name="pid"/> to exit. A killed grandchild's parent is gone, so it's reaped by whoever adopts it,
    /// when that gets to it: a zombie is dead all the same. No deadline but the test's, so one never killed fails it.
    /// </summary>
    public static async Task ExitedAsync(int pid, CancellationToken ct)
    {
        while (Running(pid))
        {
            await Task.Delay(20, ct);
        }
    }

    private static bool Running(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            string stat;
            try
            {
                stat = File.ReadAllText($"/proc/{pid}/stat");
            }
            catch (IOException)
            {
                return false;
            }
            // Its state follows its name in parentheses, which may hold anything.
            return stat[stat.LastIndexOf(')') + 2] is not ('Z' or 'X');
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static Task<(int Code, string Output)> DotnetAsync(string workingDirectory, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null) =>
        RunAsync(Child.Dotnet(args, workingDirectory, environment), timeout, ct);
}

/// <summary>
/// A test's child processes and its calls of the CLI (whose own processes run under the call's deadline), each with its own
/// time, in the order it runs them. Their times sum to no more than three quarters of the test's own, checked as the plan
/// is made, so a stall fails with what the process said (and what ran before it) rather than at xUnit's timeout with
/// nothing; the rest is setup, and the diagnostic. A process the plan doesn't name next fails the test, so every one is counted.
/// </summary>
internal sealed class Steps
{
    private readonly (string Name, TimeSpan Limit)[] _plan;
    private int _next;

    public Steps(int timeoutMs, params (string Name, TimeSpan Limit)[] plan)
    {
        _plan = plan;
        var total = plan.Aggregate(TimeSpan.Zero, (sum, step) => sum + step.Limit);
        Assert.True(total <= TimeSpan.FromMilliseconds(timeoutMs) * 0.75,
            $"The test's processes may take {total} together, over three quarters of its own {TimeSpan.FromMilliseconds(timeoutMs)}: a stall would hit xUnit's timeout first. Fix: tighten a step, or give the test more.");
    }

    public TimeSpan Next(string name)
    {
        Assert.True(_next < _plan.Length && _plan[_next].Name == name,
            $"The test ran '{name}' as process {_next + 1}, where its plan names {(_next < _plan.Length ? $"'{_plan[_next].Name}'" : "none")}. Fix: plan it, so its time counts.");
        return _plan[_next++].Limit;
    }
}

public sealed class StepsTests
{
    [Fact]
    public void Every_scaffold_tests_processes_fit_inside_its_own_time()
    {
        _ = ScaffoldOneLineTests.Plan();
        _ = ScaffoldPipelineTests.Plan();
        _ = ScaffoldAdapterTests.Plan();
        _ = ScaffoldAdapterTests.ActingPlan();
        _ = ScaffoldWebTests.Plan();
        _ = ScaffoldDevTests.Plan();
        _ = ScaffoldDevTests.MigrationPlan();
        _ = ScaffoldToolTests.Plan();
        _ = ScaffoldToolTests.PlainPlan();
        _ = ScaffoldToolTests.SignInPlan();
        _ = ScaffoldSearchMigrationTests.Plan();
        _ = ScaffoldSymlinkTests.Plan();
    }

    [Fact]
    public void A_plan_over_its_tests_time_or_a_process_it_doesnt_name_fails()
    {
        Assert.Throws<Xunit.Sdk.TrueException>(() => new Steps(60_000, ("build", TimeSpan.FromSeconds(46))));
        var steps = new Steps(60_000, ("build", TimeSpan.FromSeconds(20)));
        Assert.Throws<Xunit.Sdk.TrueException>(() => steps.Next("test"));
    }
}

public sealed class ProcessesTests
{
    private static ProcessStartInfo Shell(string script) => new("sh", ["-c", script]);

    [Fact(Timeout = 60_000)]
    public async Task A_cancelled_run_leaves_nothing_running()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pid = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Processes.RunAsync(new ProcessStartInfo("sleep", "30"), TimeSpan.FromMinutes(1), cancel.Token,
            started: id => { pid = id; cancel.CancelAfter(TimeSpan.FromMilliseconds(200)); }));

        Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid));
    }

    [Fact(Timeout = 60_000)]
    public async Task A_run_past_its_time_fails_with_what_it_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");

        var failed = await Assert.ThrowsAsync<Xunit.Sdk.FailException>(() =>
            Processes.RunAsync(Shell("echo started; sleep 30"), TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken));

        Assert.Contains("didn't finish within 00:00:00.5000000 (it was still running), and was killed. What it said:\nstarted", failed.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_run_whose_output_something_it_started_holds_open_fails_rather_than_hangs()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh is Unix's.");

        // The shell exits at once; the sleep it left behind, outside its tree, keeps its output open past the test's time, as
        // a build server would.
        var failed = await Assert.ThrowsAsync<Xunit.Sdk.FailException>(() =>
            Processes.RunAsync(Shell("sleep 40 & echo started"), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));

        Assert.Contains("(it exited, but something it started held its output open)", failed.Message, StringComparison.Ordinal);
        Assert.Contains("started", failed.Message, StringComparison.Ordinal);
    }
}
