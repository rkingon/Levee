using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Levee.Cli;

/// <summary><c>dotnet levee dev jobs</c>: the checkout's queue as its collector reads it, one job, and a retry.</summary>
internal static class DevJobsCommand
{
    // Without --failed or --stuck: what's still to do or went wrong; completed jobs are a page of noise.
    private const string Unfinished = "pending,running,failed,dead,cancelled";

    public static async Task<int> RunAsync(Args args, string directory, TextWriter output, CancellationToken ct)
    {
        var json = args.Flag("json");
        switch (args.Positionals(1))
        {
            case []:
                {
                    using var client = DevClient.Open(directory);
                    var listed = await client.GetAsync($"/jobs?state={States(args.Flag("failed"), args.Flag("stuck"))}&last={Last(args)}", ct);
                    await output.WriteAsync(json ? Dev.Indented(listed) + "\n" : DevJobsText.List(Read<DevJobList>(listed), DateTimeOffset.UtcNow));
                    return 0;
                }
            case ["retry", var id]:
                {
                    using var client = DevClient.Open(directory);
                    // A rescue is asked for the attempt read here, so one that's started since isn't the one taken back.
                    var seen = Read<DevJob>(await client.GetAsync($"/jobs/{Id(id)}", ct));
                    var attempt = seen is { State: DevJobState.Running, AttemptedAt: { } at } ? $"?attemptedAt={Uri.EscapeDataString(at.ToString("O", CultureInfo.InvariantCulture))}" : "";
                    var retried = await client.PostAsync($"/jobs/{Id(id)}/retry{attempt}", null, ct);
                    await output.WriteAsync(json ? Dev.Indented(retried) + "\n" : DevJobsText.Retried(Read<DevJob>(retried)));
                    return 0;
                }
            case ["retry"]:
                throw new CliException("dotnet levee dev jobs retry takes the job's id. Fix: dotnet levee dev jobs retry <id>, its id as dotnet levee dev jobs lists it.");
            case [var id]:
                {
                    using var client = DevClient.Open(directory);
                    var one = await client.GetAsync($"/jobs/{Id(id)}", ct);
                    await output.WriteAsync(json ? Dev.Indented(one) + "\n" : DevJobsText.One(Read<DevJob>(one), DateTimeOffset.UtcNow));
                    return 0;
                }
            default:
                throw new CliException("dotnet levee dev jobs takes a job's id, or retry and its id. Fix: dotnet levee dev jobs [--failed] [--stuck], dotnet levee dev jobs <id>, or dotnet levee dev jobs retry <id>.");
        }
    }

    internal static string States(bool failed, bool stuck) =>
        (failed, stuck) switch
        {
            (true, true) => "failed,dead,stuck",
            (true, false) => "failed,dead",
            (false, true) => "stuck",
            _ => Unfinished,
        };

    private static string Id(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n.ToString(CultureInfo.InvariantCulture)
        : throw new CliException($"{id} isn't a job's id. Fix: the number dotnet levee dev jobs lists first on its line.");

    private static string Last(Args args) =>
        args.Option("last") is not { } last ? "50"
        : int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n.ToString(CultureInfo.InvariantCulture)
        : throw new CliException($"--last {last} isn't a count. Fix: --last 20.");

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, DevJson.Served)
        ?? throw new CliException("The collector answered with nothing. Fix: run dotnet levee dev again.");
}

/// <summary>The queue in lines a person reads at a terminal; <c>--json</c> is the collector's own.</summary>
internal static class DevJobsText
{
    public static string List(DevJobList list, DateTimeOffset now)
    {
        var text = new StringBuilder();
        if (list.Jobs.Count == 0)
        {
            text.Append("No jobs in those states.\n");
        }
        foreach (var job in list.Jobs)
        {
            text.Append(CultureInfo.InvariantCulture, $"{job.Id,8}  {State(job),-9}  {Name(job)}  attempt {job.Attempt}/{job.MaxAttempts}  {When(job, now)}\n");
        }
        if (list.Truncated)
        {
            text.Append("Not every running job was read for stuck ones: the oldest may be stuck too.\n");
        }
        if (list.Jobs.Any(j => j.Stuck))
        {
            text.Append(CultureInfo.InvariantCulture, $"stuck: running with no sign of its run for {list.StuckAfterSeconds / 60} minutes or more; Oxbow can't say whether its Worker still holds it.\n");
        }
        if (list.Jobs.Count > 0)
        {
            text.Append("dotnet levee dev jobs <id> shows one, with its attempts; dotnet levee dev jobs retry <id> runs one that isn't running again, or asks Oxbow's rescuer for a stuck one.\n");
        }
        return text.ToString();
    }

    public static string One(DevJob job, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Job {job.Id}  {State(job)}  {Name(job)}  ({job.Kind}, queue {job.Queue})\n");
        text.Append(CultureInfo.InvariantCulture, $"  attempt {job.Attempt} of {job.MaxAttempts}; created {Ago(job.CreatedAt, now)}; {When(job, now)}\n");
        if (job.LinkedCallId is { } call)
        {
            text.Append(CultureInfo.InvariantCulture, $"  enqueued by call {call}: dotnet levee dev trace {call}\n");
            text.Append("  (each attempt is a call of its own, linked to it; other jobs that call enqueued are linked to it too)\n");
        }
        if (job.Attempts is { Count: > 0 } attempts)
        {
            text.Append("  attempts that failed:\n");
            foreach (var attempt in attempts)
            {
                text.Append(CultureInfo.InvariantCulture, $"    {attempt.Attempt,3}  {attempt.At.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z  {Ended(attempt)}\n");
            }
            if (attempts.Any(a => a.End == JobFailures.Ended.Threw && a.Code is null))
            {
                text.Append("  An app's own code is its attempt's call's: dotnet levee dev trace shows it; what was thrown is in the Worker's log.\n");
            }
        }
        if (job is { State: DevJobState.Running, RescueRequestedAt: { } requested })
        {
            text.Append(CultureInfo.InvariantCulture, $"  {RescueRequested} (asked {Ago(requested, now)})\n");
        }
        if (job.State != DevJobState.Running)
        {
            text.Append(CultureInfo.InvariantCulture, $"dotnet levee dev jobs retry {job.Id} runs it again.\n");
        }
        else if (job is { Stuck: true, RescueRequestedAt: null })
        {
            text.Append(CultureInfo.InvariantCulture, $"dotnet levee dev jobs retry {job.Id} asks Oxbow's rescuer to take it back.\n");
        }
        return text.ToString();
    }

    public static string Retried(DevJob job) => job is { State: DevJobState.Running, RescueRequestedAt: not null }
        ? string.Create(CultureInfo.InvariantCulture, $"Job {job.Id} ({Name(job)}) is {State(job)} on attempt {job.Attempt} of {job.MaxAttempts}: {RescueRequested}.\n")
        : string.Create(CultureInfo.InvariantCulture, $"Job {job.Id} ({Name(job)}) is {State(job)} now, attempt {job.Attempt} of {job.MaxAttempts} so far: a Worker takes it as Oxbow makes it available.\n");

    // Dev reads the queue without running a node of it, so whether the app's Host leads is Oxbow's to know, not dev's.
    private const string RescueRequested =
        "rescue requested; the app's leader applies it within ~30 s, once the app's Host runs and leads the queue, deciding as for any stuck job "
        + "(retried, discarded when out of attempts, cancelled if a cancel was requested, or left running while its Worker's timeout holds it)";

    private static string State(DevJob job) => job.Stuck ? "stuck" : job.State.ToString().ToLowerInvariant();

    private static string Name(DevJob job) => job.Operation ?? job.Process ?? job.Kind;

    private static string Ended(DevJobAttempt attempt) => attempt.End switch
    {
        JobFailures.Ended.Rescued => "rescued by Oxbow's rescuer",
        JobFailures.Ended.TimedOut => "timed out",
        JobFailures.Ended.Cancelled => "cancelled",
        _ => $"threw {attempt.Exception ?? "an exception"}{(attempt.Code is { } code ? $": {code}" : "")}{(attempt.Trace is { } trace ? $" (trace {trace})" : "")}",
    };

    private static string When(DevJob job, DateTimeOffset now) => job.State switch
    {
        DevJobState.Pending => $"due {Ago(job.ScheduledAt, now)}",
        DevJobState.Running => job.LastSeenAt is { } seen ? $"last seen {Ago(seen, now)}" : "running",
        DevJobState.Failed => $"next try {Ago(job.ScheduledAt, now)}",
        _ => job.FinalizedAt is { } ended ? $"ended {Ago(ended, now)}" : "",
    };

    internal static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var span = now - at;
        var future = span < TimeSpan.Zero;
        span = span.Duration();
        var said = span.TotalSeconds < 60 ? $"{(int)span.TotalSeconds}s"
            : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes}m"
            : span.TotalHours < 48 ? $"{(int)span.TotalHours}h"
            : $"{(int)span.TotalDays}d";
        return future ? $"in {said}" : $"{said} ago";
    }
}
