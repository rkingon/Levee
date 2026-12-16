using Levee.Events;

namespace Levee;

[Brief("A second drain, or one whose receiver acts on what it's sent (a workflow)",
    Shape = "Another e.Drain(name, EventsFrom.Now, ...) in o.Events(...) with its own filter (d.Filter.Committed().On<CreateInvoice>()): each drain its own cursor, buffer and losses, starting where told, taking what its filter selects.",
    Index = "`e.Drain(name, EventsFrom.Now, ...)` with `d.Filter.On<T>()`",
    Doc = "docs/events.md#Several drains")]
public static class LeveeEventsOptionsExtensions
{
    /// <summary>
    /// The app's product-event drains (Levee.Events, referenced from the project that declares the app's context), declared
    /// where it composes its operations: <c>AddLeveeOperations(configuration, o => o.Events(e => e.Drain(...)))</c>.
    /// </summary>
    public static LeveeOptions Events(this LeveeOptions options, Action<EventsOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configure);
        configure(options.Module<EventsOptions>());
        return options;
    }
}
