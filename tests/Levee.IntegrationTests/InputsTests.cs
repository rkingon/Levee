using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A write held to the inputs of the root it read, not to every write of it, as the runtime role.</summary>
public sealed class InputsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IHost> BuildAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'est_plans'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table est_plans (id uuid primary key, tenant text not null, name text not null, rate numeric not null);
                {LeveeSchema.Isolation("est_plans", "tenant")}
                create table est_steps (id uuid primary key, plan_id uuid not null references est_plans (id) on delete cascade, tenant text not null,
                  hours numeric not null, note text not null);
                {LeveeSchema.Isolation("est_steps", "tenant")}
                {LeveeSchema.ChildOf("est_steps", "plan_id", "est_plans", "id", "tenant")}
                create table est_estimates (plan_id uuid not null, tenant text not null, total numeric not null);
                {LeveeSchema.Isolation("est_estimates", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<EstimatesDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<EstimatesDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private static async Task<(Guid Plan, Guid Step, PlanRead Read)> OpenAndReadAsync(Dispatcher dispatcher, string tenant, Member ada)
    {
        var (plan, step) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new OpenPlan(tenant, plan, step), ada, Ct)).IsSuccess);
        var read = await dispatcher.SendAsync(new ReadPlan(tenant, plan), ada, Ct);
        Assert.True(read.IsSuccess, read.Error?.Message);
        return (plan, step, read.Value);
    }

    public static TheoryData<string, string?> Changes() => new()
    {
        { "rename", null },
        { "step-note", null },
        { "rate-scale", null },
        { "rate", LeveeErrors.Stale },
        { "step-hours", LeveeErrors.Stale },
        { "step-added", LeveeErrors.Stale },
        { "step-removed", LeveeErrors.Stale },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_publish_held_to_its_inputs_lands_over_a_change_they_dont_read_and_is_stale_over_one_they_do(string change, string? refused)
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (plan, step, read) = await OpenAndReadAsync(dispatcher, tenant, ada);

        var changed = await dispatcher.SendAsync(new ChangePlan(tenant, plan, step, change), ada, Ct);
        Assert.True(changed.IsSuccess, changed.Error?.Message);
        var published = await dispatcher.SendAsync(new PublishEstimate(tenant, plan, read.Version, read.Inputs), ada, Ct);

        Assert.Equal(refused, published.Error?.Code);
        Assert.Equal(refused is null ? 1 : 0, await postgres.CountAsync("select count(*) from est_estimates where plan_id = $1", plan));
    }

    [Fact]
    public async Task A_publish_held_to_the_version_alone_is_stale_over_any_change()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (plan, step, read) = await OpenAndReadAsync(dispatcher, tenant, ada);
        Assert.True((await dispatcher.SendAsync(new ChangePlan(tenant, plan, step, "rename"), ada, Ct)).IsSuccess);

        var published = await dispatcher.SendAsync(new PublishEstimate(tenant, plan, read.Version, Inputs: null), ada, Ct);

        Assert.Equal(LeveeErrors.Stale, published.Error?.Code);
    }

    /// <summary>
    /// A read sees one snapshot, whoever reads: a guest's (read committed before 0.13.0) loads a plan, a write commits a step and
    /// a rate between, and its next statements read the plan as it loaded it, so its inputs are fingerprinted, not stale. A
    /// write still reads what committed before each statement.
    /// </summary>
    [Fact]
    public async Task A_guests_read_of_a_root_and_its_rows_in_two_statements_sees_one_snapshot_around_a_commit()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (plan, _, _) = await OpenAndReadAsync(dispatcher, tenant, ada);
        var guest = new Visitor($"guest-{tenant}", tenant, "session");

        async Task<(int Loaded, int Then, string? Inputs, bool Stale)> ReadAroundAsync(bool readOnly)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope(tenant, ReadOnly: readOnly), guest, Unwitnessed.Instance, Ct);
            var db = scope.ServiceProvider.GetRequiredService<EstimatesDb>();
            var loaded = await db.Set<EstPlan>().Include(p => p.Steps).SingleAsync(p => p.Id == plan, Ct);
            await using (var writer = new NpgsqlConnection(postgres.App))
            {
                await writer.OpenAsync(Ct);
                await using var tx = await writer.BeginTransactionAsync(Ct);
                foreach (var sql in new[]
                {
                    "select set_config('levee.scope', $1, true)",
                    "update est_plans set rate = rate + 1 where tenant = $1",
                    "insert into est_steps (id, plan_id, tenant, hours, note) select gen_random_uuid(), id, tenant, 1, 'more' from est_plans where tenant = $1",
                })
                {
                    await using var command = new NpgsqlCommand(sql, writer, tx);
                    command.Parameters.Add(new NpgsqlParameter { Value = tenant });
                    await command.ExecuteNonQueryAsync(Ct);
                }
                await tx.CommitAsync(Ct);
            }
            var then = await db.Set<EstStep>().CountAsync(s => s.PlanId == plan, Ct);
            try
            {
                return (loaded.Steps.Count, then, await db.InputsOfAsync(loaded, "estimate", Ct), false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return (loaded.Steps.Count, then, null, true);
            }
        }

        var read = await ReadAroundAsync(readOnly: true);
        var write = await ReadAroundAsync(readOnly: false);

        Assert.Equal((1, 1, false), (read.Loaded, read.Then, read.Stale));
        Assert.NotNull(read.Inputs);
        Assert.Equal((2, 3, true), (write.Loaded, write.Then, write.Stale));
    }

    [Fact]
    public async Task Inputs_fingerprinted_over_steps_loaded_in_part_are_refused()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (plan, _, _) = await OpenAndReadAsync(dispatcher, tenant, ada);

        var read = await dispatcher.SendAsync(new ReadPlan(tenant, plan, InPart: true), ada, Ct);

        Assert.Equal((ErrorKind.Internal, false), (read.Error?.Kind, read.Error?.Transient));
    }
}

public sealed class EstPlan : IAggregateRoot
{
    public Guid Id { get; set; }

    public string Tenant { get; set; } = "";

    public string Name { get; set; } = "";

    public decimal Rate { get; set; }

    public uint Version { get; private set; }

    public List<EstStep> Steps { get; private set; } = [];
}

public sealed class EstStep
{
    public Guid Id { get; set; }

    public Guid PlanId { get; set; }

    public string Tenant { get; set; } = "";

    public decimal Hours { get; set; }

    public string Note { get; set; } = "";
}

internal sealed class EstimatesDb(DbContextOptions<EstimatesDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<EstPlan>(e =>
        {
            e.ToTable("est_plans");
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Tenant).HasColumnName("tenant");
            e.Property(p => p.Name).HasColumnName("name");
            e.Property(p => p.Rate).HasColumnName("rate").HasColumnType("numeric");
            e.HasMany(p => p.Steps).WithOne().HasForeignKey(s => s.PlanId).IsRequired();
            e.HasInputs("estimate", p => p.Rate).WithParts(p => p.Steps, s => s.Hours);
        });
        modelBuilder.Entity<EstStep>(e =>
        {
            e.ToTable("est_steps");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.PlanId).HasColumnName("plan_id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
            e.Property(s => s.Hours).HasColumnName("hours").HasColumnType("numeric");
            e.Property(s => s.Note).HasColumnName("note");
        });
    }
}

public interface IEstPlans : IRepository<EstPlan>
{
    void Add(EstPlan plan);

    Task<EstPlan> FindAsync(Guid plan, bool inPart, CancellationToken ct);

    Task<string> InputsOfAsync(EstPlan plan, CancellationToken ct);

    Task<int> RunAsync(FormattableString sql, CancellationToken ct);
}

[Adapter]
internal sealed class EfEstPlans(EstimatesDb db) : IEstPlans
{
    public void Add(EstPlan plan) => db.Add(plan);

    public async Task<EstPlan> FindAsync(Guid plan, bool inPart, CancellationToken ct) => inPart
        ? await db.Set<EstPlan>().Include(p => p.Steps.Where(s => s.Hours > 100)).SingleAsync(p => p.Id == plan, ct)
        : await db.Set<EstPlan>().Include(p => p.Steps).SingleAsync(p => p.Id == plan, ct);

    public Task<string> InputsOfAsync(EstPlan plan, CancellationToken ct) => db.InputsOfAsync(plan, "estimate", ct);

    public Task<int> RunAsync(FormattableString sql, CancellationToken ct) => db.Database.ExecuteSqlAsync(sql, ct);
}

public sealed record PlanRead(uint Version, string Inputs);

[Operation("probe.plan_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenPlan(string Tenant, Guid Plan, Guid Step) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.plan_read", "member", Summary = "Reads a plan with its inputs' fingerprint.")]
public sealed record ReadPlan(string Tenant, Guid Plan, bool InPart = false) : IOperation<PlanRead>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.plan_change", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangePlan(string Tenant, Guid Plan, Guid Step, string Change) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.plan_publish", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PublishEstimate(string Tenant, Guid Plan, uint Version, string? Inputs) : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    Guid IReadVersionedOperation<Guid>.ReadRootId => Plan;

    uint IReadVersionedOperation<Guid>.ReadVersion => Version;

    string? IReadVersionedOperation<Guid>.ReadInputs => Inputs;
}

internal sealed class OpenPlanHandler(IEstPlans plans) : IOperationHandler<OpenPlan, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenPlan operation, OperationContext context, CancellationToken ct)
    {
        var plan = new EstPlan { Id = operation.Plan, Tenant = operation.Tenant, Name = "plan", Rate = 1.50m };
        plan.Steps.Add(new EstStep { Id = operation.Step, PlanId = operation.Plan, Tenant = operation.Tenant, Hours = 8, Note = "first" });
        plans.Add(plan);
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class ReadPlanHandler(IEstPlans plans) : IOperationHandler<ReadPlan, PlanRead>
{
    public async Task<Result<PlanRead>> HandleAsync(ReadPlan operation, OperationContext context, CancellationToken ct)
    {
        var plan = await plans.FindAsync(operation.Plan, operation.InPart, ct);
        return new PlanRead(plan.Version, await plans.InputsOfAsync(plan, ct));
    }
}

internal sealed class ChangePlanHandler(IEstPlans plans) : IOperationHandler<ChangePlan, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ChangePlan operation, OperationContext context, CancellationToken ct)
    {
        var plan = await plans.FindAsync(operation.Plan, inPart: false, ct);
        var step = plan.Steps.Single(s => s.Id == operation.Step);
        switch (operation.Change)
        {
            case "rename":
                plan.Name = "renamed";
                break;
            case "step-note":
                step.Note = "noted";
                break;
            case "rate-scale":
                // The same rate at another scale: stored 1.5 where it was 1.50, with a rename that moves the version.
                await plans.RunAsync($"update est_plans set rate = 1.5, name = 'rescaled' where id = {operation.Plan}", ct);
                break;
            case "rate":
                plan.Rate = 2m;
                break;
            case "step-hours":
                step.Hours = 9;
                break;
            case "step-added":
                plan.Steps.Add(new EstStep { Id = context.NewId(), PlanId = plan.Id, Tenant = plan.Tenant, Hours = 1, Note = "more" });
                break;
            default:
                plan.Steps.Remove(step);
                break;
        }
        return Unit.Value;
    }
}

internal sealed class PublishEstimateHandler(IEstPlans plans) : IOperationHandler<PublishEstimate, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishEstimate operation, OperationContext context, CancellationToken ct)
    {
        await plans.RunAsync($"insert into est_estimates (plan_id, tenant, total) values ({operation.Plan}, {operation.Tenant}, 12)", ct);
        return Unit.Value;
    }
}
