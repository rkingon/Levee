using System.Text.Json;
using System.Text.Json.Serialization;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Oxbow;

namespace Examples.Composition;

// begin-snippet: event-drains
internal static class Drains
{
    public static IOxbowBuilder AddDrains(this IOxbowBuilder oxbow, IConfiguration configuration, IHostEnvironment environment) =>
        // A deployment with no drain role drains nothing.
        !configuration.GetSection("Postgres:Logins:drain").Exists() ? oxbow : oxbow
            // Every operation and declared event, the audit's first record first: a warehouse's backfill, of what customers did,
            // the company's own operators left out as their principal declares them.
            .AddLeveeEvents("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain("events"), o =>
            {
                o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain");
                o.Filter.WithoutSubjects(SubjectKind.Operator);
            })
            // Only committed notes, from now: a receiver that acts on what it's sent is never sent history.
            .AddLeveeEvents("workflows", EventsFrom.Now, sp => new ObjectStoreDrain(sp.GetRequiredService<IObjectStore>()), o =>
            {
                o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain");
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
    // The reference drain's lines: snake_cased (event_id), nulls left out.
    private static readonly JsonSerializerOptions Lines = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Keyed by the batch: a retry after a lost answer writes the same object again, with the same events or more.
    public Task DeliverAsync(EventBatch batch, CancellationToken ct) =>
        store.PutAsync($"events/{batch.Id}.jsonl", string.Join('\n', batch.Events.Select(e => JsonSerializer.Serialize(e, Lines))), ct);
}
// end-snippet
