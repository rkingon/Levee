using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;

namespace Levee.IntegrationTests;

/// <summary>
/// What an app's exporter subscribed to Levee's spans (and ASP.NET Core's, as an app's would be) receives, kept to be read
/// back by trace: tests run at once, so a test reads only the trace it caused, or the spans linked to it.
/// </summary>
internal sealed class Traced : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<Activity> _ended = new();
    private readonly MeterListener _metrics = new();
    private readonly ConcurrentQueue<Measured> _measured = new();

    public Traced()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is LeveeTelemetry.ActivitySourceName or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ended.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
        _metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == LeveeTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _metrics.SetMeasurementEventCallback<double>((instrument, value, tags, _) => _measured.Enqueue(Measure(instrument, value, tags)));
        _metrics.SetMeasurementEventCallback<long>((instrument, value, tags, _) => _measured.Enqueue(Measure(instrument, value, tags)));
        _metrics.Start();
    }

    /// <summary>What Levee's meter recorded while one of the trace's spans was current.</summary>
    public IReadOnlyList<Measured> MeasuredIn(ActivityTraceId trace, string instrument) => [.. _measured.Where(m => m.Trace == trace && m.Instrument == instrument)];

    /// <summary>What Levee's meter recorded while <paramref name="span"/> was current: a job's run, whose trace is its own.</summary>
    public IReadOnlyList<Measured> MeasuredUnder(Activity span, string instrument) => [.. _measured.Where(m => m.Trace == span.TraceId && m.Span == span.SpanId && m.Instrument == instrument)];

    private static Measured Measure(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var named = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            named[tag.Key] = tag.Value;
        }
        return new Measured(instrument.Name, value, named, Activity.Current?.TraceId, Activity.Current?.SpanId);
    }

    /// <summary>A root of the test's own, current in its flow from here: what it dispatches is in this trace.</summary>
    public static Activity Root() => new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();

    public IReadOnlyList<Activity> InTrace(ActivityTraceId trace) => [.. _ended.Where(s => s.TraceId == trace)];

    public IReadOnlyList<Activity> LinkedTo(ActivityTraceId trace) => [.. _ended.Where(s => s.Links.Any(l => l.Context.TraceId == trace))];

    /// <summary>
    /// A trace's spans as an agent reads them from a collector (<c>aspire otel spans --trace-id … --format Json</c>): each
    /// span's name, source, parent, status, attributes and events, and nothing the dispatcher's code would explain.
    /// </summary>
    public static string Json(IEnumerable<Activity> spans) => JsonSerializer.Serialize(spans.OrderBy(s => s.StartTimeUtc).Select(s => new
    {
        name = s.DisplayName,
        source = s.Source.Name,
        spanId = s.SpanId.ToHexString(),
        parentSpanId = s.ParentSpanId == default ? null : s.ParentSpanId.ToHexString(),
        status = s.Status.ToString(),
        attributes = s.TagObjects.ToDictionary(t => t.Key, t => t.Value?.ToString()),
        events = s.Events.Select(e => new { name = e.Name, attributes = e.Tags.ToDictionary(t => t.Key, t => t.Value?.ToString()) }),
    }), Indented);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public void Dispose()
    {
        _listener.Dispose();
        _metrics.Dispose();
    }
}

internal sealed record Measured(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags, ActivityTraceId? Trace, ActivitySpanId? Span);
