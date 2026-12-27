using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Levee.Cli;

/// <summary>
/// Every process the CLI starts, run to its end within a time or killed with everything it started: a stall fails the
/// command naming what stalled and what it said, and never leaves its caller (an agent's shell, a CI job) waiting.
/// </summary>
internal static class Child
{
    /// <summary>A restore and compile: generous for a cold one, well short of a CI job's own limit.</summary>
    public static readonly TimeSpan Build = TimeSpan.FromMinutes(15);

    /// <summary>An evaluation (<c>dotnet msbuild -getItem</c>), which compiles nothing.</summary>
    public static readonly TimeSpan Evaluate = TimeSpan.FromMinutes(2);

    /// <summary>
    /// What every build and evaluation passes: a reused node or a build server it starts outlives it, and one that holds its
    /// output open makes a reader waiting for that output's end wait on the server.
    /// </summary>
    public static readonly string[] NoNodeReuse = ["-nodeReuse:false"];

    /// <summary><see cref="NoNodeReuse"/> and, for <c>dotnet build</c> (which alone takes it), no compiler or Razor server.</summary>
    public static readonly string[] NoBuildServers = [.. NoNodeReuse, "--disable-build-servers"];

    // After a kill, how long its output may stay open: a process it started outside its tree (a build server) can hold it forever.
    private static readonly TimeSpan Drain = TimeSpan.FromSeconds(5);

    /// <param name="Output">What it wrote to standard output alone.</param>
    /// <param name="Said">Everything it wrote, both streams, in the order it arrived.</param>
    internal sealed record Ran(int Code, string Output, string Said);

    // The muxer running this tool (dotnet tool exec, a local tool); a global tool's shim isn't one, so PATH's.
    private static string Executable =>
        Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet";

    /// <summary>
    /// <paramref name="start"/> without what dev hands a Host it runs (its collector and token, its providers' choice and
    /// recordings), whatever the shell that ran the tool holds: a build, an install, git or docker is no Host, and dev hands
    /// its own run's to the Hosts it runs alone, after this.
    /// </summary>
    public static ProcessStartInfo Unhanded(ProcessStartInfo start)
    {
        foreach (var variable in (string[])[DevShapes.CollectorVariable, DevShapes.TokenVariable, DevShapes.PublicUrlVariable, DevProviders.Variable, DevProviders.RecordingsVariable])
        {
            start.Environment.Remove(variable);
        }
        return start;
    }

    /// <param name="inherits">What it inherits, where that isn't this process's own environment.</param>
    public static ProcessStartInfo Dotnet(IEnumerable<string> args, string? directory = null, IReadOnlyDictionary<string, string>? environment = null,
        IReadOnlyDictionary<string, string>? inherits = null)
    {
        var start = new ProcessStartInfo(Executable);
        if (inherits is not null)
        {
            start.Environment.Clear();
            foreach (var (name, value) in inherits)
            {
                start.Environment[name] = value;
            }
        }
        Unhanded(start);
        if (directory is not null)
        {
            start.WorkingDirectory = directory;
        }
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            Set(start, name, value);
        }
        return start;
    }

    /// <summary>
    /// <paramref name="name"/> set for the child, every other spelling of it that it would inherit removed: a .NET process's
    /// configuration and MSBuild read a name in any case, so one left beside it could be the one read.
    /// </summary>
    private static void Set(ProcessStartInfo start, string name, string value)
    {
        foreach (var other in start.Environment.Keys.Where(k => k != name && string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(other);
        }
        start.Environment[name] = value;
    }

    /// <summary>
    /// Runs <paramref name="start"/> to its end. Past <paramref name="timeout"/> it's killed and the command fails
    /// (<see cref="CliException"/>); cancelled, it's killed and the cancellation carries the same account.
    /// </summary>
    /// <param name="output">Each line it writes to standard output, as it writes it.</param>
    /// <param name="error">Each line it writes to standard error, as it writes it.</param>
    /// <param name="keep">Whether what it says is kept for <see cref="Ran"/>: not for a process that runs as long as it likes.</param>
    /// <param name="shown">How a failure names it, where its arguments aren't to be repeated (a secret given to the app's Tool).</param>
    public static async Task<Ran> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct,
        Action<string>? output = null, Action<string>? error = null, Action<int>? started = null, bool keep = true, string? shown = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        var (stdout, said) = (new StringBuilder(), new StringBuilder());
        void Heard(string? line, bool isOutput)
        {
            if (line is null)
            {
                return;
            }
            if (keep)
            {
                lock (said)
                {
                    said.AppendLine(line);
                    if (isOutput)
                    {
                        stdout.AppendLine(line);
                    }
                }
            }
            (isOutput ? output : error)?.Invoke(line);
        }
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Heard(e.Data, isOutput: true);
        process.ErrorDataReceived += (_, e) => Heard(e.Data, isOutput: false);
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new CliException($"Couldn't run {start.FileName}: {e.Message}. Fix: put the .NET SDK's dotnet on PATH.");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        started?.Invoke(process.Id);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            // It also waits for the output to close: a process it started that holds it open is a stall too.
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            var exited = process.HasExited;
            process.Kill(entireProcessTree: true);
            using var drained = new CancellationTokenSource(Drain);
            try
            {
                await process.WaitForExitAsync(drained.Token);
            }
            catch (OperationCanceledException)
            {
            }
            string heard;
            lock (said)
            {
                heard = said.ToString();
            }
            var why = exited ? "it exited, but something it started held its output open" : "it was still running";
            var command = shown ?? $"{start.FileName} {string.Join(' ', start.ArgumentList)}";
            if (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException($"{command} was cancelled ({why}), and was killed. What it said:\n{heard}", ct);
            }
            throw new CliException($"{command} didn't finish within {timeout} ({why}), and was killed. What it said:\n{heard}"
                + "Fix: run it yourself to see where it stops (a build server or another build holding a lock is the usual cause).");
        }
        lock (said)
        {
            return new(process.ExitCode, stdout.ToString(), said.ToString());
        }
    }
}
