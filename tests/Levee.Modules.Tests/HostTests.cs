using Levee.EntityFrameworkCore;
using Levee.Fixtures.Tally;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Modules.Tests;

/// <summary>
/// What a module of Levee's own brings beyond its schema: its Host side, activated and mapped by the Host that serves it
/// (a scheme, middleware, a store of its own, endpoints taking the Host's caller); in every process that composes it, an
/// admission and an outcome's recorder asked as the app's are, and a hosted service; and its work on the queue, registered
/// with Levee's own whichever is added first, and run by the process that works the queue.
/// </summary>
public sealed class HostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LeveePostgres> StartAsync() =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
            DrainRole = "drain",
        }, Ct);

    private static WebApplicationBuilder Builder(LeveePostgres postgres, bool activate = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<TallyDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (activate)
        {
            builder.Services.AddLeveeTally(_ => NpgsqlDataSource.Create(postgres.Drain!));
        }
        return builder;
    }

    private static Principal? Caller(Microsoft.AspNetCore.Http.HttpContext http) =>
        http.User.Identity is { IsAuthenticated: true, Name: { } name } ? new Member(name, "unscoped") : null;

    [Fact]
    public async Task Activated_and_mapped_its_Host_side_serves_with_its_scheme_its_middleware_and_its_own_store()
    {
        await using var postgres = await StartAsync();
        await using var app = Builder(postgres).Build();
        app.UseAuthentication();
        app.MapLeveeTally(Caller);
        await app.StartAsync(Ct);
        var tenant = $"a-{Guid.NewGuid():N}";
        Assert.True((await app.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteTally(Guid.CreateVersion7(), tenant, "one"), new Member("ada", tenant), Ct)).IsSuccess);
        using var client = app.GetTestClient();

        using var anonymous = await client.GetAsync(new Uri("/tally/greet", UriKind.Relative), Ct);
        using var greet = new HttpRequestMessage(HttpMethod.Get, "/tally/greet") { Headers = { { "X-Tally-User", "ada" } } };
        using var greeted = await client.SendAsync(greet, Ct);
        using var drain = new HttpRequestMessage(HttpMethod.Get, "/tally/drained") { Headers = { { "X-Tally-User", "ada" } } };
        using var drained = await client.SendAsync(drain, Ct);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Hello, ada.", await greeted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("on", greeted.Headers.GetValues(TallyHostExtensions.Header).Single());
        Assert.Equal("1", await drained.Content.ReadAsStringAsync(Ct));
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task Mapped_without_its_activation_its_Host_side_refuses_with_the_call_that_activates_it()
    {
        await using var postgres = await StartAsync();
        await using var app = Builder(postgres, activate: false).Build();

        var refused = Assert.Throws<InvalidOperationException>(() => app.MapLeveeTally(Caller));

        Assert.Contains("Fix: builder.Services.AddLeveeTally(<YourStore>)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_admission_and_its_outcomes_are_asked_as_the_apps_and_its_hosted_service_starts_with_the_Host()
    {
        await using var postgres = await StartAsync();
        using var host = Builder(postgres, activate: false).Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var record = host.Services.GetRequiredService<TallyRecord>();
        var open = $"a-{Guid.NewGuid():N}";

        var admitted = await dispatcher.SendAsync(new NoteTally(Guid.CreateVersion7(), open, "one"), new Member("ada", open), Ct);
        var refused = await dispatcher.SendAsync(new NoteTally(Guid.CreateVersion7(), TallyAdmission.Closed, "two"), new Member("ada", TallyAdmission.Closed), Ct);

        Assert.True(admitted.IsSuccess);
        Assert.Equal(LeveeErrors.InvalidInput, refused.Error!.Code);
        Assert.True(record.Started);
        Assert.Equal(["tally.note", "tally.note"], record.Outcomes);
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Its_work_on_the_queue_is_registered_whichever_of_the_composition_and_Levees_jobs_comes_first(bool composedFirst)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create("Host=localhost"));
        if (composedFirst)
        {
            services.AddLeveeOperations();
        }
        services.AddLeveeOxbow(_ => NpgsqlDataSource.Create("Host=localhost"), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 1 }).AddLeveeJobs();
        if (!composedFirst)
        {
            services.AddLeveeOperations();
        }
        using var provider = services.BuildServiceProvider();

        Assert.Single(services, d => d.ServiceType == typeof(TallyRecountWorker) || d.ImplementationType == typeof(TallyRecountWorker));
        Assert.Single(provider.GetRequiredService<IOptions<OxbowOptions>>().Value.PeriodicJobs, j => j.Name == "levee_tally_recount");
    }

    [Fact]
    public async Task Its_queued_and_periodic_jobs_run_in_the_process_that_works_the_queue_as_the_jobs_role_their_work_as_the_apps()
    {
        await using var postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Jobs = true,
            Modules = LeveeComposition.Modules,
            DrainRole = "drain",
        }, Ct);
        var enqueuing = Builder(postgres, activate: false);
        enqueuing.Services.AddLeveeOxbow(jobs: null).AddLeveeJobs();
        await using var enqueues = enqueuing.Build();
        var working = Builder(postgres, activate: false);
        working.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(postgres.Jobs!), o =>
        {
            o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            o.FetchPollInterval = TimeSpan.FromMilliseconds(100);
        }).AddLeveeJobs();
        await using var works = working.Build();
        await enqueues.StartAsync(Ct);
        var tenant = $"a-{Guid.NewGuid():N}";
        var dispatcher = enqueues.Services.GetRequiredService<Dispatcher>();
        foreach (var body in new[] { "one", "two" })
        {
            Assert.True((await dispatcher.SendAsync(new NoteTally(Guid.CreateVersion7(), tenant, body), new Member("ada", tenant), Ct)).IsSuccess);
        }

        await works.StartAsync(Ct);
        await using var jobs = NpgsqlDataSource.Create(postgres.Jobs!);
        long queued;
        await using (var connection = await jobs.OpenConnectionAsync(Ct))
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await using var scope = works.Services.CreateAsyncScope();
            queued = (await scope.ServiceProvider.GetRequiredService<IOxbowClient>().InsertAsync(connection, transaction, new TallyRecount(tenant),
                new InsertOptions { Queue = "default" }, Ct)).Job.Id;
            await transaction.CommitAsync(Ct);
        }
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        (long Queued, long Periodic) completed = default;
        while (completed != (1, 1) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            await using var count = jobs.CreateCommand(
                "select count(*) filter (where id = $1), count(*) filter (where metadata ->> 'oxbow:periodic_job' = 'levee_tally_recount') "
                + "from public.oxbow_job where kind = 'levee_tally_recount' and state = 'completed'");
            count.Parameters.AddWithValue(queued);
            await using var read = await count.ExecuteReaderAsync(Ct);
            await read.ReadAsync(Ct);
            completed = (read.GetInt64(0), read.GetInt64(1));
        }
        await works.StopAsync(Ct);
        await enqueues.StopAsync(Ct);

        Assert.Equal((1L, 1L), completed);
        Assert.Equal([new TallyRecounted(null, 0, "app"), new TallyRecounted(tenant, 2, "app")],
            works.Services.GetRequiredService<TallyRecord>().Recounts.OrderBy(r => r.Partition, StringComparer.Ordinal));
        Assert.Empty(enqueues.Services.GetRequiredService<TallyRecord>().Recounts);
        await using var periodic = jobs.CreateCommand("select count(*) from public.oxbow_job where kind = 'levee_tally_recount' and metadata ? 'oxbow:periodic_job'");
        Assert.Equal(1L, await periodic.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public void A_process_that_only_enqueues_registers_the_modules_workers_and_schedules_none_of_its_work()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create("Host=localhost"));
        services.AddLeveeOperations();
        services.AddLeveeOxbow(jobs: null).AddLeveeJobs();
        using var provider = services.BuildServiceProvider();

        Assert.Contains(services, d => d.ServiceType == typeof(TallyRecountWorker) || d.ImplementationType == typeof(TallyRecountWorker));
        Assert.DoesNotContain(provider.GetRequiredService<IOptions<OxbowOptions>>().Value.PeriodicJobs, j => j.Name == "levee_tally_recount");
    }
}
