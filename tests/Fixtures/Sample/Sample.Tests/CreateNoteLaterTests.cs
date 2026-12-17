using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Sample.Tests;

/// <summary>Postgres as production has it, with Oxbow's tables, for a Host that works the queue.</summary>
public sealed class JobsDatabase : IAsyncLifetime
{
    public LeveePostgres Postgres { get; private set; } = null!;

    public async ValueTask InitializeAsync() =>
        Postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Sql = SampleSchema.Sql,
            // The modules of Levee's own the Sample composes, as its owner's deploy step installs them.
            Modules = LeveeComposition.Modules,
            // No Host here runs a drain: the product events' tests grant theirs.
            DrainRole = null,
            Jobs = true,
        });

    public async ValueTask DisposeAsync() => await Postgres.DisposeAsync();
}

/// <summary><c>notes.create_later</c>: the note it enqueues is written by the Host's worker, after the send commits.</summary>
public sealed class CreateNoteLaterTests(JobsDatabase database) : IClassFixture<JobsDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_note_asked_for_later_is_written_by_the_queue()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Logging.AddProvider(new TestOutputLogs(line => TestContext.Current.TestOutputHelper?.WriteLine(line)));
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database.Postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(database.Postgres.Jobs!), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 1 })
            .AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddSingleton<IJobPrincipals, RestoreMembers>();
        using var host = builder.Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"acme-{Guid.NewGuid():N}";
        var ada = new Member($"ada@{tenant}", tenant);

        var queued = await dispatcher.SendAsync(new CreateNoteLater(ada.Tenant, "Later"), ada, Ct);

        Assert.True(queued.IsSuccess, queued.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        IReadOnlyList<NoteView> notes = [];
        while (notes.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            notes = (await dispatcher.SendAsync(new ListNotes(ada.Tenant), ada, Ct)).Value;
        }
        Assert.Equal("Later", Assert.Single(notes).Text);
        await host.StopAsync(Ct);
    }
}

/// <summary>A job runs as the member who enqueued it, found as these tests name members: <c>ada@&lt;tenant&gt;</c>.</summary>
internal sealed class RestoreMembers : IJobPrincipals
{
    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult<Principal>(new Member(job.Subject, job.Subject[(job.Subject.IndexOf('@', StringComparison.Ordinal) + 1)..]));
}
