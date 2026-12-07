using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A quota declared on its operation, counted as the runtime role, never the owner.</summary>
public sealed class QuotaTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IHost> BuildAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'stamps'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table stamps (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation("stamps", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<StampsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<StampsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_write_past_its_limit_is_refused_until_the_window_ends_and_a_rolled_back_one_gives_its_call_back()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        // A call that fails after its count rolls back with it: the count too.
        Assert.Equal("stamp.refused", (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7(), Fail: true), ada, Ct)).Error?.Code);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.Equal(ErrorKind.Unavailable, third.Error?.Kind);
        Assert.InRange(third.Error!.RetryAfter!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from stamps where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_repeat_its_key_answers_is_not_counted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var stamp = new PutStamp(tenant, Guid.CreateVersion7());

        Assert.True((await dispatcher.SendAsync(stamp, ada, "key-1", Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

        Assert.True((await dispatcher.SendAsync(stamp, ada, "key-1", Ct)).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).Error?.Code);
    }

    [Fact]
    public async Task Two_callers_at_the_last_slot_are_counted_once_each()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

        var both = await Task.WhenAll(
            dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct),
            dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.QuotaExceeded);
    }

    [Fact]
    public async Task A_read_counts_its_kept_answer_too_and_by_scope_whoever_calls()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var grace = new Member($"grace@{tenant}", tenant);

        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new CountStamps(tenant), grace, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        // Another tenant's scope has its own count.
        var (other, alan) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new CountStamps(other), alan, Ct)).IsSuccess);
    }

    [Fact]
    public async Task A_read_whose_count_cant_be_taken_is_refused_unless_it_declares_it_may_run_uncounted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        // Checked at its first operation, which the store passes; the count is lost after.
        Assert.True((await dispatcher.SendAsync(new CountStampsUncounted(tenant), ada, Ct)).IsSuccess);
        await postgres.ExecuteAsync("revoke execute on function levee_quota_take(text, text, text, integer, integer) from app");
        try
        {
            var refused = await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct);
            var allowed = await dispatcher.SendAsync(new CountStampsUncounted(tenant), ada, Ct);

            Assert.False(refused.IsSuccess);
            Assert.NotEqual(LeveeErrors.QuotaExceeded, refused.Error?.Code);
            Assert.True(allowed.IsSuccess);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_quota_take(text, text, text, integer, integer) to app");
        }
    }

    [Fact]
    public async Task A_call_of_the_same_quota_inside_one_that_holds_its_count_is_contention_not_a_wait_forever()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var nested = await dispatcher.SendAsync(new PutStampTwice(tenant, Guid.CreateVersion7(), Guid.CreateVersion7()), ada, Ct);

        Assert.Equal(LeveeErrors.Contention, nested.Error?.Code);
    }
}

public sealed class Stamp(Guid id, string tenant) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;
}

internal sealed class StampsDb(DbContextOptions<StampsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Stamp>(e =>
        {
            e.ToTable("stamps");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
        });
    }
}

public interface IStamps : IRepository<Stamp>
{
    void Add(Stamp stamp);

    Task<int> CountAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfStamps(StampsDb db) : IStamps
{
    public void Add(Stamp stamp) => db.Add(stamp);

    public Task<int> CountAsync(CancellationToken ct) => db.Set<Stamp>().CountAsync(ct);
}

[Operation("probe.stamp_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["stamp.refused"])]
[Quota("probe.stamps", By = QuotaBy.Subject, Limit = 2, WindowSeconds = 3600)]
public sealed record PutStamp(string Tenant, Guid Stamp, bool Fail = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Puts a stamp, then sends another of the same quota while its own count is held.</summary>
[Operation("probe.stamp_put_twice", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
[Quota("probe.stamps", By = QuotaBy.Subject, Limit = 2, WindowSeconds = 3600)]
public sealed record PutStampTwice(string Tenant, Guid First, Guid Second) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.stamp_count", "member", Summary = "Counts the stamps.")]
[Cached(Seconds = 60)]
[Quota("probe.lookups", By = QuotaBy.Scope, Limit = 2, WindowSeconds = 3600)]
public sealed record CountStamps(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.stamp_count_uncounted", "member", Summary = "Counts the stamps, counted when it can be.")]
[Quota("probe.lookups_allowed", By = QuotaBy.Subject, Limit = 5, WindowSeconds = 3600, WhenUncounted = Uncounted.Allow)]
public sealed record CountStampsUncounted(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PutStampHandler(IStamps stamps) : IOperationHandler<PutStamp, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutStamp operation, OperationContext context, CancellationToken ct)
    {
        stamps.Add(new Stamp(operation.Stamp, operation.Tenant));
        return Task.FromResult(operation.Fail ? Error.Conflict("stamp.refused", "Refused after its count.") : Result<Unit>.Success(Unit.Value));
    }
}

internal sealed class PutStampTwiceHandler(IStamps stamps, Dispatcher dispatcher) : IOperationHandler<PutStampTwice, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PutStampTwice operation, OperationContext context, CancellationToken ct)
    {
        stamps.Add(new Stamp(operation.First, operation.Tenant));
        return await dispatcher.SendAsync(new PutStamp(operation.Tenant, operation.Second), context.Principal, ct);
    }
}

internal sealed class CountStampsHandler(IStamps stamps) : IOperationHandler<CountStamps, int>
{
    public async Task<Result<int>> HandleAsync(CountStamps operation, OperationContext context, CancellationToken ct) => await stamps.CountAsync(ct);
}

internal sealed class CountStampsUncountedHandler(IStamps stamps) : IOperationHandler<CountStampsUncounted, int>
{
    public async Task<Result<int>> HandleAsync(CountStampsUncounted operation, OperationContext context, CancellationToken ct) => await stamps.CountAsync(ct);
}
