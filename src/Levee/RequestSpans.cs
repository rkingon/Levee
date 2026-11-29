using System.Diagnostics;

namespace Levee;

/// <summary>
/// Every request's server span names its route and never its values: as it stops, <c>url.path</c> becomes its
/// <c>http.route</c> (the template, <c>/status/{token}</c>), or goes when no route matched, and <c>url.query</c> and
/// <c>url.full</c> go. A path carries a link's token or an id, a query a subscription's input, and a trace is shipped and
/// kept elsewhere. No ASP.NET Core type is needed: its spans are read by their source's name and OpenTelemetry's conventions.
/// </summary>
internal static class RequestSpans
{
    private const string Source = "Microsoft.AspNetCore";

    // A listener of the process, made as Levee is registered: before the container exists, so before any exporter it
    // builds. Listeners are told a span stopped in the order they were made, and an exporter reads the span as it's told,
    // so only a listener made first changes what it ships. It sees every server span of the source, OpenTelemetry's own
    // replacement for one (a propagator that chose another parent) and ASP.NET Core's natively tagged ones alike.
    private static readonly Lazy<ActivityListener> Listener = new(() =>
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Source,
            // The least of every listener's answer is none, so this one never changes what's sampled or recorded.
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
            SampleUsingParentId = static (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.None,
            ActivityStopped = Hold,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    });

    public static void Listen() => _ = Listener.Value;

    internal static void Hold(Activity span)
    {
        if (span.Kind == ActivityKind.Server && span.Source.Name == Source)
        {
            span.SetTag("url.path", span.GetTagItem("http.route") as string)
                .SetTag("url.query", null)
                .SetTag("url.full", null);
        }
    }
}
