using System.Diagnostics;

namespace Levee.Oxbow;

/// <summary>
/// Oxbow's spans, which Levee enlists, tell a failure as Levee's own do: by status and kind, never by text. Oxbow writes an
/// errored job's or a failed enqueue's exception message into its span's status, and that message is whatever failed (an
/// operation's refusal, a constraint quoting the value it refused): as each stops, its status keeps its code alone, and a
/// tag of an exception's text is taken off.
/// </summary>
internal static class OxbowSpans
{
    private static readonly string[] Texts = ["exception.message", "exception.stacktrace", "otel.status_description"];

    // Made as Oxbow is registered, before the container builds any exporter: listeners are told a span stopped in the order
    // they were registered, and an exporter reads the span as it's told, so only a listener made first changes what it ships.
    private static readonly Lazy<ActivityListener> Listener = new(() =>
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Oxbow", StringComparison.Ordinal),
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
        if (span.StatusDescription is not null)
        {
            span.SetStatus(span.Status);
        }
        foreach (var text in Texts)
        {
            if (span.GetTagItem(text) is not null)
            {
                span.SetTag(text, null);
            }
        }
    }
}
