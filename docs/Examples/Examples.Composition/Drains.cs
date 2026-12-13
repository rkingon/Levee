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
    public static IOxbowBuilder AddDrains(this IOxbowBuilder oxbow, IConfiguration configuration, IHostEnvironment environment)
    {
        // A deployment with no drain role drains nothing.
        if (!configuration.GetSection("Postgres:Logins:drain").Exists())
        {
            return oxbow;
        }
        // Every operation and declared event, the audit's first record first: a warehouse's backfill, of what customers did,
        // the company's own operators left out as their principal declares them.
        oxbow.AddLeveeEvents("warehouse", EventsFrom.Beginning, _ => new JsonLinesEventDrain("events"), o =>
        {
            o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain");
            o.Filter.WithoutSubjects(SubjectKind.Operator);
        });
        // begin-snippet: event-drain-workflows
        // Only committed notes, from now: a receiver that acts on what it's sent is never sent history. Only where a bucket is
        // set, so a developer's machine drains to JSON Lines alone.
        if (configuration["Events:S3:Bucket"] is { Length: > 0 } bucket)
        {
            oxbow.AddLeveeEvents("workflows", EventsFrom.Now, sp => new S3EventDrain(sp.GetRequiredService<IAmazonS3>(), bucket), o =>
            {
                o.DataSource = _ => LeveeDataSource.Create(configuration, environment, "drain");
                o.Filter.Committed().On<CreateNote>().On<NotesImported>();
            });
            oxbow.Services.AddScoped<IStartCheck, S3DrainAtStart>(); // its client composed, or the Host doesn't start
        }
        // end-snippet
        return oxbow;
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
