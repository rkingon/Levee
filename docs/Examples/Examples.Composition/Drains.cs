using Amazon.S3;
using Examples.Contracts;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Examples.Composition;

// begin-snippet: event-drains
internal static class EventDrains
{
    public static EventsOptions Drains(this EventsOptions events, IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // A deployment with no drain role drains nothing.
        if (!configuration.GetSection("Postgres:Logins:drain").Exists())
        {
            return events;
        }
        // Every operation and declared event, the audit's first record first: a warehouse's backfill, of what customers did,
        // the company's own operators left out as their principal declares them.
        events.Drain("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain(configuration["Events:Directory"] ?? "events"), d =>
        {
            d.Login = "drain"; // its role the Tool grants, read from this same declaration
            d.Filter.WithoutSubjects(SubjectKind.Operator);
        });
        // begin-snippet: event-drain-workflows
        // Only committed notes, from now: a receiver that acts on what it's sent is never sent history. Only where a bucket is
        // set, so a developer's machine drains to JSON Lines alone.
        if (configuration["Events:S3:Bucket"] is { Length: > 0 } bucket)
        {
            events.Drain("workflows", EventsFrom.Now, sp => new S3EventDrain(sp.GetRequiredService<IAmazonS3>(), bucket), d =>
            {
                d.Login = "drain";
                d.WakeOnCommit = true; // run as a note commits, not at its next Interval
                d.Filter.Committed().On<CreateNote>().On<NotesImported>();
            });
            services.AddScoped<IStartCheck, S3DrainAtStart>(); // its client composed, or the Host doesn't start
        }
        // end-snippet
        return events;
    }
}
// end-snippet

// begin-snippet: s3-client
// The S3 drain's client: AWS's own endpoint, or a store that speaks S3's API (R2, MinIO) at its ServiceURL, addressed by path.
// Its credentials come from the SDK's own chain (the environment, a profile, the instance's role), never a setting of the app's.
internal static class EventStorage
{
    public static IServiceCollection AddEventStorage(this IServiceCollection services, IConfiguration configuration) =>
        configuration["Events:S3:Bucket"] is not { Length: > 0 } ? services
            : services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(configuration["Events:S3:ServiceUrl"] is { Length: > 0 } url
                ? new AmazonS3Config { ServiceURL = url, ForcePathStyle = true }
                : new AmazonS3Config()));
}
// end-snippet
