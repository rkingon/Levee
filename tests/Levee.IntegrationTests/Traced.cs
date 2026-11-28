using System.Collections.Concurrent;
using System.Diagnostics;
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

    public Traced()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is LeveeTelemetry.ActivitySourceName or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ended.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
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

    public void Dispose() => _listener.Dispose();
}
