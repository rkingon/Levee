using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee.Testing's hooks a test holds Levee's own paths with: a job's run held at the barrier for one operation in one scope
/// alone, and Levee's failures made as Levee makes them.
/// </summary>
public sealed class TestingHooksTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(out JobBarrier barrier)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddScoped<IJobPrincipals, RestoreOrRefuse>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        barrier = builder.Services.AddLeveeJobBarrier();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task EnqueueAsync(IHost host, string tenant, Member member, Guid id, bool reminder = false)
    {
        var queued = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueMessage(id, tenant, EndWork.Succeeds, 3, null, reminder), member, Ct);
        Assert.True(queued.IsSuccess, queued.Error?.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_held_at_the_barrier_waits_in_its_scope_alone_until_its_released(bool reminder)
    {
        using var host = Build(out var barrier);
        await host.StartAsync(Ct);
        var (held, ada) = NewTenant();
        var (other, bob) = NewTenant();
        var (heldId, otherId) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        using var hold = reminder ? barrier.Hold<SendReminder>(held) : barrier.Hold<SendMessage>(held);

        await EnqueueAsync(host, held, ada, heldId, reminder);
        await EnqueueAsync(host, other, bob, otherId, reminder);
        await hold.ReachedAsync(Ct);
        await StepHosts.EventuallyAsync(() => Task.FromResult(Ends.Ran.ContainsKey(otherId)));

        // Mid-flight: queued, taken by a worker, and not yet run.
        Assert.False(Ends.Ran.ContainsKey(heldId));
        hold.Release();
        await StepHosts.EventuallyAsync(() => Task.FromResult(Ends.Ran.ContainsKey(heldId)));
        await host.StopAsync(Ct);
    }

    [Fact]
    public void A_refusal_made_for_a_test_is_levees_own_code_as_the_kind_levee_answers_it_as()
    {
        var unavailable = LeveeRefusals.Of(LeveeErrors.ProviderUnavailable);
        var holder = LeveeRefusals.Of(LeveeErrors.HolderElsewhere, "Not this holder.");
        var bug = LeveeRefusals.Internal();
        var repeated = LeveeRefusals.Internal("trace-1", repeats: true);
        var thrown = LeveeRefusals.Failed(holder);

        Assert.Equal((ErrorKind.Unavailable, true), (unavailable.Kind, unavailable.Transient));
        Assert.Equal((ErrorKind.Forbidden, "Not this holder."), (holder.Kind, holder.Message));
        Assert.Equal((ErrorKind.Internal, true, 32), (bug.Kind, bug.Transient, bug.Trace!.Length));
        Assert.Equal((ErrorKind.Internal, false, "trace-1"), (repeated.Kind, repeated.Transient, repeated.Trace));
        Assert.Same(holder, thrown.Error);
        Assert.Null(thrown.InnerException);
        Assert.Contains("Fix: a code of LeveeErrors", Assert.Throws<ArgumentException>(() => LeveeRefusals.Of("access.denied")).Message, StringComparison.Ordinal);
        Assert.Contains("Fix: LeveeRefusals.Internal()", Assert.Throws<ArgumentException>(() => LeveeRefusals.Of(LeveeErrors.Internal)).Message, StringComparison.Ordinal);
    }
}
