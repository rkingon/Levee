using Examples.Contracts;
using Levee;
using Levee.Oxbow;
using Oxbow;

namespace Examples.Host;

// begin-snippet: event-drains
internal static class Drains
{
    public static IOxbowBuilder AddDrains(this IOxbowBuilder oxbow, IConfiguration configuration) =>
        // A deployment with no drain role drains nothing.
        configuration.GetConnectionString("Drain") is not { } drainRole ? oxbow : oxbow
            // Every event, the audit's first record first: a warehouse's backfill.
            .AddLeveeEvents("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain("events"), o => o.ConnectionString = drainRole)
            // Only committed notes, from now: a receiver that acts on what it's sent is never sent history.
            .AddLeveeEvents("workflows", EventsFrom.Now, sp => new ObjectStoreDrain(sp.GetRequiredService<IObjectStore>()), o =>
            {
                o.ConnectionString = drainRole;
                o.Filter.Committed().On<CreateNote>().On<NotesImported>();
            });
}
// end-snippet

/// <summary>Where a vendor's object store is written: the app's own, registered where it composes.</summary>
internal interface IObjectStore
{
    Task PutAsync(string key, string content, CancellationToken ct);
}

// begin-snippet: event-drain
internal sealed class ObjectStoreDrain(IObjectStore store) : IEventDrain
{
    // Keyed by the batch: a retry after a lost answer writes the same object again, with the same events or more.
    public Task DeliverAsync(EventBatch batch, CancellationToken ct) =>
        store.PutAsync($"events/{batch.Id}.jsonl", string.Join('\n', batch.Events.Select(e => System.Text.Json.JsonSerializer.Serialize(e))), ct);
}
// end-snippet
