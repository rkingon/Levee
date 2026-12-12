using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>
/// What every alpha.5 trial agent reached for a row lock (<c>for update</c>) to hold, held without one: a rule across rows
/// by the one aggregate whose child rows they are, and work split across workers by one job per item.
/// </summary>
public sealed class RuleAcrossRowsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build<TContext>(bool jobs = false)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        var oxbow = builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 2 });
        if (jobs)
        {
            oxbow.AddLeveeJobs();
        }
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_rule_across_a_teams_members_holds_when_two_change_different_members_at_once()
    {
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var team = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new Sample.Contracts.FormTeam(team, tenant, "crew"), ada, Ct)).IsSuccess);
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var member in new[] { first, second })
        {
            Assert.True((await dispatcher.SendAsync(new Sample.Contracts.AddMember(team, tenant, member, $"{member}@example.com"), ada, Ct)).IsSuccess);
            Assert.True((await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", member, null), ada, Ct)).IsSuccess);
        }

        // Each steps a different lead down, read committed, with no lock: the team's version is all that holds the rule.
        var stepped = await Task.WhenAll(
            dispatcher.SendAsync(new StepDownHeld(tenant, team, first), ada, Ct),
            dispatcher.SendAsync(new StepDownHeld(tenant, team, second), ada, Ct));

        Assert.Single(stepped, s => s.IsSuccess);
        Assert.Equal(LeveeErrors.Stale, Assert.Single(stepped, s => !s.IsSuccess).Error!.Code);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1 and lead", team));
        // Tried again on the version that won, the rule refuses it.
        var retried = await dispatcher.SendAsync(new StepDownHeld(tenant, team, stepped[0].IsSuccess ? second : first), ada, Ct);
        Assert.Equal("team.lead", retried.Error!.Code);
    }

    [Fact]
    public async Task A_teams_last_lead_neither_steps_down_nor_is_removed()
    {
        // Every way a lead leaves asks the rule, not only the one the concurrency test races.
        using var host = Build<SampleDbContext>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, lead, other) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new Sample.Contracts.FormTeam(team, tenant, "crew"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new Sample.Contracts.AddMember(team, tenant, lead, "lead@example.com"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new Sample.Contracts.AddMember(team, tenant, other, "other@example.com"), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new TeamProbe(tenant, team, "promote", lead, null), ada, Ct)).IsSuccess);

        var removed = await dispatcher.SendAsync(new Sample.Contracts.RemoveMember(team, tenant, lead), ada, Ct);
        var stepped = await dispatcher.SendAsync(new TeamProbe(tenant, team, "step-down", lead, null), ada, Ct);
        var removedOther = await dispatcher.SendAsync(new Sample.Contracts.RemoveMember(team, tenant, other), ada, Ct);

        Assert.Equal(("team.lead", "team.lead"), (removed.Error?.Code, stepped.Error?.Code));
        Assert.True(removedOther.IsSuccess);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from team_members where team_id = $1 and lead", team));
    }

    [Fact]
    public async Task Members_each_an_aggregate_of_their_own_both_commit_and_break_the_rule_between_them()
    {
        // The shape the rule above can't hold in: each seat's version is its own row's, so changing two seats conflicts nowhere.
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'seats'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table seats (id uuid primary key, tenant text not null, team uuid not null, lead boolean not null);
                {LeveeSchema.Isolation("seats", "tenant")}
                """);
        }
        using var host = Build<SeatsDb>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (team, first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.True((await dispatcher.SendAsync(new SeatLeads(tenant, team, [first, second]), ada, Ct)).IsSuccess);

        var stepped = await Task.WhenAll(
            dispatcher.SendAsync(new StepDownSeatHeld(tenant, team, first), ada, Ct),
            dispatcher.SendAsync(new StepDownSeatHeld(tenant, team, second), ada, Ct));

        Assert.All(stepped, s => Assert.True(s.IsSuccess));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from seats where team = $1 and lead", team));
    }

    [Fact]
    public async Task One_job_per_item_issues_each_once_however_often_the_run_runs()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'bills'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table bills (id uuid primary key, tenant text not null, due_at timestamptz not null, issued_at timestamptz, issues int not null default 0);
                {LeveeSchema.Isolation("bills", "tenant")}
                """);
        }
        using var host = Build<BillsDb>(jobs: true);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var bills = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        Assert.True((await dispatcher.SendAsync(new OpenBills(tenant, bills), ada, Ct)).IsSuccess);

        // Two runs before any worker starts: Unique skips the second run's jobs, each equal to one still to run.
        var first = await dispatcher.SendAsync(new IssueDueBills(tenant), ada, Ct);
        var again = await dispatcher.SendAsync(new IssueDueBills(tenant), ada, Ct);
        Assert.Equal((3, 0), (first.Value, again.Value));
        // Oxbow's workers alone: the host's start validates every versioned probe in this assembly against BillsDb.
        var workers = host.Services.GetServices<IHostedService>().ToList();
        foreach (var worker in workers)
        {
            await worker.StartAsync(Ct);
        }
        // Oxbow works once the Host has started, which a Host started by hand never says: said here, as its start would.
        ((Microsoft.Extensions.Hosting.Internal.ApplicationLifetime)host.Services.GetRequiredService<IHostApplicationLifetime>()).NotifyStarted();
        await EndedAsync(tenant, 3);
        // A run after they've run: nothing is live to be equal to, so Unique queues each again, and the job's own check of
        // what's persisted (the bill issued) is what keeps it from being issued twice.
        var rerun = await dispatcher.SendAsync(new IssueDueBills(tenant), ada, Ct);
        Assert.Equal(3, rerun.Value);
        await EndedAsync(tenant, 6);
        foreach (var worker in workers)
        {
            await worker.StopAsync(Ct);
        }

        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%' || $1 || '%' and state <> 'completed'", tenant));
        Assert.Equal(3, await postgres.CountAsync("select count(*) from bills where tenant = $1 and issued_at is not null and issues = 1", tenant));
    }

    private async Task EndedAsync(string tenant, int jobs)
    {
        const string Ended = "select count(*) from oxbow_job where args::text like '%' || $1 || '%' and state in ('completed', 'cancelled', 'discarded')";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync(Ended, tenant) < jobs && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(jobs, await postgres.CountAsync(Ended, tenant));
    }
}

/// <summary>Steps a lead down, held until another has read the same team.</summary>
[Operation("probe.team_step_down_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["team.lead"])]
public sealed record StepDownHeld(string Tenant, Guid Team, Guid Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StepDownHeldHandler(ITeamProbe teams) : IOperationHandler<StepDownHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StepDownHeld operation, OperationContext context, CancellationToken ct)
    {
        var team = await teams.FindAsync(new TeamId(operation.Team), ct);
        await Overlap.MeetAsync(operation.Team, ct);
        return team.StepDown(operation.Member);
    }
}

/// <summary>A team's member as an aggregate of its own, the team named by its id.</summary>
public sealed class Seat : IAggregateRoot
{
    private Seat(Guid id, string tenant, Guid team)
    {
        Id = id;
        Tenant = tenant;
        Team = team;
        Lead = true;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Guid Team { get; private set; }

    public bool Lead { get; private set; }

    public static Seat Take(Guid id, string tenant, Guid team) => new(id, tenant, team);

    public void StepDown() => Lead = false;
}

internal sealed class SeatsDb(DbContextOptions<SeatsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Seat>(e =>
        {
            e.ToTable("seats");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
            e.Property(s => s.Team).HasColumnName("team");
            e.Property(s => s.Lead).HasColumnName("lead");
        });
    }
}

public interface ISeats : IRepository<Seat>
{
    void Add(Seat seat);

    Task<Seat> FindAsync(Guid id, CancellationToken ct);

    /// <summary>The rule checked in the adapter: read committed, it sees only what's committed as it asks.</summary>
    Task<bool> AnotherLeadAsync(Guid team, Guid seat, CancellationToken ct);
}

[Adapter]
internal sealed class EfSeats(SeatsDb db) : ISeats
{
    public void Add(Seat seat) => db.Add(seat);

    public Task<Seat> FindAsync(Guid id, CancellationToken ct) => db.Set<Seat>().SingleAsync(s => s.Id == id, ct);

    public Task<bool> AnotherLeadAsync(Guid team, Guid seat, CancellationToken ct) =>
        db.Set<Seat>().AnyAsync(s => s.Team == team && s.Id != seat && s.Lead, ct);
}

[Operation("probe.seat_leads", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record SeatLeads(string Tenant, Guid Team, Guid[] Seats) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SeatLeadsHandler(ISeats seats) : IOperationHandler<SeatLeads, Unit>
{
    public Task<Result<Unit>> HandleAsync(SeatLeads operation, OperationContext context, CancellationToken ct)
    {
        foreach (var seat in operation.Seats)
        {
            seats.Add(Seat.Take(seat, operation.Tenant, operation.Team));
        }
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>Steps a seat down if the team has another lead, held until another has checked the same team.</summary>
[Operation("probe.seat_step_down_held", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["team.lead"])]
public sealed record StepDownSeatHeld(string Tenant, Guid Team, Guid Seat) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StepDownSeatHeldHandler(ISeats seats) : IOperationHandler<StepDownSeatHeld, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StepDownSeatHeld operation, OperationContext context, CancellationToken ct)
    {
        var seat = await seats.FindAsync(operation.Seat, ct);
        if (!await seats.AnotherLeadAsync(operation.Team, operation.Seat, ct))
        {
            return Error.Conflict("team.lead", "A team keeps a lead.");
        }
        await Overlap.MeetAsync(operation.Team, ct);
        seat.StepDown();
        return Unit.Value;
    }
}

/// <summary>A bill, issued once: what's persisted of it says whether it has been.</summary>
public sealed class Bill : IAggregateRoot
{
    private Bill(Guid id, string tenant, DateTimeOffset dueAt)
    {
        Id = id;
        Tenant = tenant;
        DueAt = dueAt;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public DateTimeOffset DueAt { get; private set; }

    public DateTimeOffset? IssuedAt { get; private set; }

    /// <summary>How often it was issued: what the test reads, never more than once.</summary>
    public int Issues { get; private set; }

    public static Bill Open(Guid id, string tenant, DateTimeOffset dueAt) => new(id, tenant, dueAt);

    public void Issue(DateTimeOffset now)
    {
        IssuedAt = now;
        Issues++;
    }
}

internal sealed class BillsDb(DbContextOptions<BillsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Bill>(e =>
        {
            e.ToTable("bills");
            e.Property(b => b.Id).HasColumnName("id");
            e.Property(b => b.Tenant).HasColumnName("tenant");
            e.Property(b => b.DueAt).HasColumnName("due_at");
            e.Property(b => b.IssuedAt).HasColumnName("issued_at");
            e.Property(b => b.Issues).HasColumnName("issues");
        });
    }
}

public interface IBills : IRepository<Bill>
{
    void Add(Bill bill);

    Task<Bill> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Every bill due by now, issued or not: a run may find one its last run's job already issued.</summary>
    Task<List<Guid>> DueAsync(DateTimeOffset now, CancellationToken ct);
}

[Adapter]
internal sealed class EfBills(BillsDb db) : IBills
{
    public void Add(Bill bill) => db.Add(bill);

    public Task<Bill> FindAsync(Guid id, CancellationToken ct) => db.Set<Bill>().SingleAsync(b => b.Id == id, ct);

    public Task<List<Guid>> DueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.Set<Bill>().Where(b => b.DueAt <= now).Select(b => b.Id).ToListAsync(ct);
}

[Operation("probe.bills_open", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record OpenBills(string Tenant, Guid[] Bills) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class OpenBillsHandler(IBills bills) : IOperationHandler<OpenBills, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenBills operation, OperationContext context, CancellationToken ct)
    {
        foreach (var bill in operation.Bills)
        {
            bills.Add(Bill.Open(bill, operation.Tenant, context.Now.AddDays(-1)));
        }
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>The run: one job per bill due, none of them claimed by a worker of the app's own. Answers how many it queued.</summary>
[Operation("probe.bills_issue_due", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueDueBills(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class IssueDueBillsHandler(IBills bills, IJobs jobs) : IOperationHandler<IssueDueBills, int>
{
    public async Task<Result<int>> HandleAsync(IssueDueBills operation, OperationContext context, CancellationToken ct)
    {
        var queued = 0;
        foreach (var id in await bills.DueAsync(context.Now, ct))
        {
            var enqueued = await jobs.EnqueueAsync(new IssueBill(operation.Tenant, id), new JobOptions(Unique: true), ct);
            if (!enqueued.IsSuccess)
            {
                return enqueued.Error;
            }
            queued += enqueued.Value.Duplicate ? 0 : 1;
        }
        return queued;
    }
}

[Operation("probe.bill_issue", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record IssueBill(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class IssueBillHandler(IBills bills) : IOperationHandler<IssueBill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(IssueBill operation, OperationContext context, CancellationToken ct)
    {
        var bill = await bills.FindAsync(operation.Id, ct);
        if (bill.IssuedAt is not null)
        {
            return Unit.Value;
        }
        bill.Issue(context.Now);
        return Unit.Value;
    }
}
