using Amazon.S3;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Levee.S3;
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
            .AddLeveeEvents("workflows", EventsFrom.Now, sp => new S3EventDrain(sp.GetRequiredService<IAmazonS3>(), "notes-events"), o =>
            {
                o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain");
                o.Filter.Committed().On<CreateNote>().On<NotesImported>();
            });
}
// end-snippet
