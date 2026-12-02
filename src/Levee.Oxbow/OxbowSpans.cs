using System.Diagnostics;

namespace Levee.Oxbow;

/// <summary>
/// Oxbow's spans, which Levee enlists, tell a failure by status alone, never by text. What Levee hands Oxbow carries a code
/// and a trace only (<see cref="Run.Ending(Error)"/>), so its text is never there to take off; an exception of Oxbow's own
/// (its enqueue's, its store's) is taken off the status here as the span stops, which an exporter whose listener was made
/// before Levee's reads first.
/// </summary>
internal static class OxbowSpans
{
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

    private static void Hold(Activity span)
    {
        if (span.StatusDescription is not null)
        {
            span.SetStatus(span.Status);
        }
    }
}
