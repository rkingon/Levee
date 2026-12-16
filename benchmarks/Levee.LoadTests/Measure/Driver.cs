using System.Diagnostics;

namespace Levee.LoadTests;

/// <summary>What one step did: the operation's name, and its error's code where it failed or was refused.</summary>
internal readonly record struct Outcome(string Op, string? Error = null)
{
    public static Outcome Of(string op, Error? error) => new(op, error?.Code);
}

/// <summary>
/// One measured step: the worker (a burst's caller) that sent it, when it started (a <see cref="Stopwatch"/> timestamp), what
/// it was, how long it took. Its worker is kept whatever the step did, a throw included, so a scenario's groups of workers
/// count every step their workers sent.
/// </summary>
internal readonly record struct Sample(int Worker, long At, string Op, long Elapsed, string? Error);

internal delegate ValueTask<Outcome> Step(int worker, long iteration, CancellationToken ct);

/// <summary>
/// A closed loop: each worker sends its next step as its last one returns, so what's measured is latency and throughput at
/// that concurrency, not at an offered rate. A warmup's steps run and aren't kept.
/// </summary>
internal static class Driver
{
    public static Task<Run> RunAsync(int workers, TimeSpan warmup, TimeSpan duration, Step step, CancellationToken ct) =>
        RunAsync(workers, warmup, duration, step, Stopwatch.GetTimestamp, ct);

    /// <param name="now">Where a step's time is read, at <see cref="Stopwatch.Frequency"/>: a test's own, so what it keeps isn't
    /// decided by how loaded the machine is.</param>
    public static async Task<Run> RunAsync(int workers, TimeSpan warmup, TimeSpan duration, Step step, Func<long> now, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        var started = now();
        var measuredFrom = started + (long)(warmup.TotalSeconds * Stopwatch.Frequency);
        var until = measuredFrom + (long)(duration.TotalSeconds * Stopwatch.Frequency);
        var kept = new List<Sample>[workers];
        await Task.WhenAll(Enumerable.Range(0, workers).Select(w => Task.Run(async () =>
        {
            var mine = kept[w] = [];
            for (var n = 0L; !ct.IsCancellationRequested; n++)
            {
                var at = now();
                if (at >= until)
                {
                    return;
                }
                Outcome outcome;
                try
                {
                    outcome = await step(w, n, ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    outcome = new("(threw)", e.GetType().Name);
                }
                var elapsed = now() - at;
                if (at >= measuredFrom)
                {
                    mine.Add(new(w, at, outcome.Op, elapsed, outcome.Error));
                }
            }
        }, ct)));
        return new(kept.SelectMany(k => k).OrderBy(s => s.At).ToList(), measuredFrom, duration);
    }

    /// <summary>
    /// <paramref name="size"/> callers released at once, each doing one thing: a burst, timed over its wall clock from the
    /// release to the last caller's answer.
    /// </summary>
    public static async Task<Run> BurstAsync(int size, Func<int, CancellationToken, Task<Outcome>> one, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callers = Enumerable.Range(0, size).Select(i => Task.Run(async () =>
        {
            await go.Task;
            var at = Stopwatch.GetTimestamp();
            Outcome outcome;
            try
            {
                outcome = await one(i, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                outcome = new("(threw)", e.GetType().Name);
            }
            return new Sample(i, at, outcome.Op, Stopwatch.GetTimestamp() - at, outcome.Error);
        }, ct)).ToList();
        var released = Stopwatch.GetTimestamp();
        go.SetResult();
        var samples = await Task.WhenAll(callers);
        var wall = TimeSpan.FromSeconds((double)(Stopwatch.GetTimestamp() - released) / Stopwatch.Frequency);
        return new([.. samples.OrderBy(s => s.At)], released, wall);
    }
}

/// <summary>The measured steps of a run, in the order they started.</summary>
internal sealed record Run(IReadOnlyList<Sample> Samples, long From, TimeSpan Duration)
{
    public IReadOnlyList<Summary> Summaries() => Summarize(Samples, Duration);

    /// <summary>
    /// The steps the workers <paramref name="among"/> sent, and those that succeeded: by the worker that sent each, never its
    /// operation's name, so a step that threw (named for nothing a scenario says) is its worker's too.
    /// </summary>
    public (int Calls, int Ok) SentBy(Func<int, bool> among)
    {
        var sent = Samples.Where(s => among(s.Worker)).ToList();
        return (sent.Count, sent.Count(s => s.Error is null));
    }

    /// <summary>The run cut into windows from its start: each window's own summaries, for drift over a long run.</summary>
    public IReadOnlyList<(TimeSpan Start, IReadOnlyList<Summary> Summaries)> Windows(TimeSpan width)
    {
        var ticks = (long)(width.TotalSeconds * Stopwatch.Frequency);
        var count = (int)Math.Ceiling(Duration / width);
        return Enumerable.Range(0, count)
            .Select(i =>
            {
                var start = From + (i * ticks);
                var inside = Samples.Where(s => s.At >= start && s.At < start + ticks).ToList();
                var last = i == count - 1 ? Duration - (width * i) : width;
                return (width * i, Summarize(inside, last));
            })
            .ToList();
    }

    public static IReadOnlyList<Summary> Summarize(IReadOnlyList<Sample> samples, TimeSpan over) => samples
        .GroupBy(s => s.Op, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => Summary.Of(g.Key, [.. g], over))
        .ToList();
}

/// <summary>
/// One operation's steps over a run: successes per second, and the latency of every step (a refusal answers too, and is
/// what a caller waited for), nearest-rank percentiles over the exact values.
/// </summary>
internal sealed record Summary(string Op, int Count, int Ok, double OkPerSecond, TimeSpan P50, TimeSpan P99, TimeSpan Max,
    IReadOnlyDictionary<string, int> Errors)
{
    public static Summary Of(string op, IReadOnlyList<Sample> samples, TimeSpan over)
    {
        var sorted = samples.Select(s => s.Elapsed).Order().ToArray();
        var ok = samples.Count(s => s.Error is null);
        var errors = samples.Where(s => s.Error is not null)
            .GroupBy(s => s.Error!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return new(op, samples.Count, ok, over > TimeSpan.Zero ? ok / over.TotalSeconds : 0,
            Ticks(Percentile(sorted, 50)), Ticks(Percentile(sorted, 99)), Ticks(sorted.Length == 0 ? 0 : sorted[^1]), errors);
    }

    /// <summary>The nearest-rank percentile: the smallest value at or above <paramref name="p"/> percent of them.</summary>
    public static long Percentile(IReadOnlyList<long> sorted, double p)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(p, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(p, 100);
        if (sorted.Count == 0)
        {
            return 0;
        }
        var rank = (int)Math.Ceiling(p / 100 * sorted.Count);
        return sorted[Math.Max(rank, 1) - 1];
    }

    private static TimeSpan Ticks(long stopwatch) => TimeSpan.FromSeconds((double)stopwatch / Stopwatch.Frequency);

    public string ErrorText => Errors.Count == 0 ? "" : string.Join(", ", Errors.Select(e => $"{e.Key} {e.Value}"));
}
