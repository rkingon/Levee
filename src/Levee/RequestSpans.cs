using System.Diagnostics;

namespace Levee;

/// <summary>
/// Every request's server span holds what Levee's own spans hold: what the platform decided, nothing the caller sent or
/// that names them. As it stops, its attributes are cut to <see cref="Kept"/>, with <c>url.path</c> its <c>http.route</c>
/// (the template, <c>/status/{token}</c>) or gone when no route matched, and its status says error or not, never why. A
/// path carries a link's token, a query a subscription's input, <c>client.address</c> the caller's IP,
/// <c>user_agent.original</c> their text, <c>server.address</c> a Host header naming a tenant, and a trace is shipped and
/// kept elsewhere. No ASP.NET Core type is needed: its spans are read by their source's name and OpenTelemetry's conventions.
/// </summary>
internal static class RequestSpans
{
    private const string Source = "Microsoft.AspNetCore";

    // An allowlist: each is bounded by the app's routes and types or by HTTP itself. A denylist would ship what the next
    // instrumentation release, an enrichment callback or a handler's own tag adds.
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal)
    {
        "http.request.method",
        "http.route",
        "http.response.status_code",
        "url.path",
        "url.scheme",
        "network.protocol.version",
        "error.type",
    };

    // A listener of the process, made as Levee is registered: before the container exists, so before any exporter it
    // builds. Listeners are told a span stopped in the order they were registered, and an exporter reads the span as it's told,
    // so only a listener made first changes what it ships. It sees every server span of the source, OpenTelemetry's own
    // replacement for one (a propagator that chose another parent) and ASP.NET Core's natively tagged ones alike.
    private static readonly Lazy<ActivityListener> Listener = new(() =>
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Source,
            // .NET takes the most any listener asks, so none never changes what's sampled or recorded.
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
        if (span.Kind != ActivityKind.Server || span.Source.Name != Source)
        {
            return;
        }
        List<string>? dropped = null;
        foreach (var tag in span.TagObjects)
        {
            if (!Kept.Contains(tag.Key))
            {
                (dropped ??= []).Add(tag.Key);
            }
        }
        if (dropped is not null)
        {
            foreach (var key in dropped)
            {
                span.SetTag(key, null);
            }
        }
        // Kestrel takes a caller's own scheme over HTTP/2 when AllowAlternateSchemes is on.
        if (span.GetTagItem("url.scheme") is not ("http" or "https"))
        {
            span.SetTag("url.scheme", null);
        }
        span.SetTag("url.path", span.GetTagItem("http.route") as string)
            .SetStatus(span.Status);
    }
}
