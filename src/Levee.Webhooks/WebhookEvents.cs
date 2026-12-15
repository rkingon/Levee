namespace Levee.Webhooks;

/// <summary>
/// The names a tenant may subscribe to: what a committed write carries to it, as this release publishes it. A write
/// operation's own event (its catalog name, or its <c>[ProductEvent]</c>'s) where its declaration lets a tenant be sent it
/// (<see cref="EventFacts.PublishedOf"/>, as the audit's writer publishes it), and each event the app declares, which a
/// write tracks.
/// </summary>
internal sealed class WebhookEvents(OperationCatalog catalog)
{
    private readonly Lazy<IReadOnlySet<string>> _names = new(() =>
        catalog.All.Select(EventFacts.PublishedOf).OfType<string>()
            .Concat(catalog.All.Select(d => d.InputType.Assembly).Distinct()
                .SelectMany(a => a.GetCustomAttributes(typeof(LeveeEventAttribute), inherit: false).OfType<LeveeEventAttribute>())
                .Select(e => EventFacts.EventOf(e.Event)))
            .ToHashSet(StringComparer.Ordinal));

    public IReadOnlySet<string> Names => _names.Value;
}
