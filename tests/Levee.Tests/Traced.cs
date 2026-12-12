using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Levee.Tests;

/// <summary>
/// What an exporter subscribed to Levee's names would receive, under one root span: tests run at once, so each sees only the
/// spans of its own trace and the measurements recorded while one of them was current.
/// </summary>
internal sealed class Traced : IDisposable
{
    private readonly Activity? _root;
    private readonly ActivityListener? _spans;
    private readonly MeterListener _metrics = new();
    private readonly ConcurrentQueue<Activity> _ended = new();
    private readonly ConcurrentQueue<Measured> _measured = new();
    private readonly ConcurrentQueue<Measured> _counted = new();

    private Traced(bool rooted, bool spans)
    {
        _root = rooted ? new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start() : null;
        var trace = _root?.TraceId;
        if (spans)
        {
            _spans = new ActivityListener
            {
                ShouldListenTo = source => source.Name == LeveeTelemetry.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = span =>
                {
                    if (trace is null || span.TraceId == trace)
                    {
                        _ended.Enqueue(span);
                    }
                },
            };
            ActivitySource.AddActivityListener(_spans);
        }
        _metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == LeveeTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _metrics.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (trace is not null && Activity.Current?.TraceId == trace)
            {
                _measured.Enqueue(new Measured(instrument.Name, instrument.Unit, value, Named(tags)));
            }
        });
        _metrics.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (trace is not null && Activity.Current?.TraceId == trace)
            {
                _counted.Enqueue(new Measured(instrument.Name, instrument.Unit, value, Named(tags)));
            }
        });
        _metrics.Start();
    }

    /// <summary>Started in the test's own flow, so what it dispatches runs under the root.</summary>
    public static Traced Start() => new(rooted: true, spans: true);

    /// <summary>The meter alone, as an app exporting metrics but no traces has it.</summary>
    public static Traced Metrics() => new(rooted: true, spans: false);

    /// <summary>Every span, under no root of the test's: for what's read back by the trace an error quotes.</summary>
    public static Traced Unrooted() => new(rooted: false, spans: true);

    public IReadOnlyList<Activity> Spans => [.. _ended];

    public IReadOnlyList<Activity> InTrace(string trace) => [.. _ended.Where(s => s.TraceId.ToHexString() == trace)];

    public IReadOnlyList<Measured> Measurements => [.. _measured];

    /// <summary>The tag sets a counter added under, in order: kept apart from <see cref="Measurements"/>, so a call's duration is still its one measurement.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Counts(string instrument)
    {
        var counted = _counted.Where(c => c.Instrument == instrument).ToList();
        Assert.All(counted, c => Assert.Equal(1, c.Value));
        return [.. counted.Select(c => c.Tags)];
    }

    private static Dictionary<string, object?> Named(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var named = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            named[tag.Key] = tag.Value;
        }
        return named;
    }

    public Activity Span(string name) => Assert.Single(_ended, s => s.DisplayName == name);

    public void Dispose()
    {
        _root?.Stop();
        _spans?.Dispose();
        _metrics.Dispose();
    }
}

internal sealed record Measured(string Instrument, string? Unit, double Value, IReadOnlyDictionary<string, object?> Tags);
