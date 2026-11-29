using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>
/// Every request's server span, in a host that maps Levee, names its route and never its values: <c>url.path</c> is the
/// matched route's template (<c>/status/{token}</c>), absent when no route matched, and <c>url.query</c> and <c>url.full</c>
/// are gone. A path carries a link's token or an id, a query a subscription's input, and a trace is shipped and kept elsewhere.
/// </summary>
internal sealed class ServerSpans : IObserver<KeyValuePair<string, object?>>
{
    // Written as the host ends the request's span, before it stops: whatever the pipeline did (a middleware that answered
    // first, a throw), and before any exporter's processor reads it. It's where OpenTelemetry's own instrumentation finishes the span.
    private const string Ending = "Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop";

    private static readonly ConditionalWeakTable<DiagnosticListener, IDisposable> Held = [];

    /// <summary>The host's own listener, so one host's requests are held and no other process-wide state is touched.</summary>
    public static void Hold(IServiceProvider services)
    {
        if (services.GetService<DiagnosticListener>() is { Name: "Microsoft.AspNetCore" } host)
        {
            Held.GetValue(host, listener => listener.Subscribe(new ServerSpans(), name => name == Ending));
        }
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Key == Ending && value.Value is HttpContext http && http.Features.Get<IHttpActivityFeature>()?.Activity is { } span)
        {
            span.SetTag("url.path", (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText)
                .SetTag("url.query", null)
                .SetTag("url.full", null);
        }
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}
