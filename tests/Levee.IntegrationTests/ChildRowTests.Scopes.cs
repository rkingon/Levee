using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class ChildRowTests
{
    /// <summary>
    /// A crew's hand polled per child by a key that isn't its own to its crew: one of the same owner would name another crew's
    /// connection, so it's refused at start; by its own key, it isn't.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_part_polled_by_a_key_other_than_its_own_roots_fails_the_hosts_start(bool own)
    {
        const string Crews = "polled_crews";
        const string Hands = "polled_hands";
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", Crews) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {Crews} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(Crews, "tenant")}
                create table {Hands} (id uuid primary key, crew_id uuid not null references {Crews} (id) on delete cascade, tenant text not null);
                {LeveeSchema.Isolation(Hands, "tenant")}
                {LeveeSchema.ChildOf(Hands, "crew_id", Crews, "id", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<PolledCrewsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PolledCrewsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddLeveeInbound<CrewHooks, CrewEvent>("crews", o =>
        {
            o.PollFrom<Crew>();
            if (own)
            {
                o.PolledPer<Crew, Hand>(h => h.CrewId, h => h.Tenant);
            }
            else
            {
                o.PolledPer<Crew, Hand>(h => h.Id, h => h.Tenant);
            }
            o.PolledBy<CrewHooks>(TimeSpan.FromHours(1));
        });
        using var host = builder.Build();

        var problems = new List<string>();
        foreach (var check in host.Services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(host.Services, Ct));
        }

        const string Refused = "The inbound source crews polls Hand per child of Crew by Id, but Hand is a part of Crew's aggregate";
        if (own)
        {
            Assert.DoesNotContain(problems, p => p.Contains("is a part of", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(problems, p => p.StartsWith(Refused, StringComparison.Ordinal) && p.Contains("o.PolledPer<Crew, Hand>(c => c.CrewId", StringComparison.Ordinal));
        }
    }

    public static TheoryData<string, string> Unheld() => new()
    {
        { nameof(UnkeyedCrewsDb), "unkeyed_hands, where Crew's Hands are kept, has no validated key to unkeyed_crews, over columns that can't be null, of Crew's id and its scope (tenant)" },
        { nameof(SharedCrewsDb), "shared_hands, where Crew's Hands are kept, isn't held by the policies shared_crews is" },
        { nameof(NullableCrewsDb), "nullable_hands, where Crew's Hands are kept, has no validated key to nullable_crews, over columns that can't be null" },
        { nameof(UnvalidatedCrewsDb), "unvalidated_hands, where Crew's Hands are kept, has no validated key to unvalidated_crews, over columns that can't be null" },
    };

    [Theory]
    [MemberData(nameof(Unheld))]
    public async Task A_child_table_not_held_to_its_roots_scope_fails_the_hosts_start(string context, string refused)
    {
        var prefix = context.Replace("CrewsDb", "", StringComparison.Ordinal).ToLowerInvariant();
        var (crews, hands) = ($"{prefix}_crews", $"{prefix}_hands");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", crews) == 0)
        {
            var held = context switch
            {
                nameof(UnkeyedCrewsDb) => LeveeSchema.Isolation(hands, "tenant"),
                nameof(SharedCrewsDb) => LeveeSchema.Shared(hands) + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
                // A key Postgres never checked against the rows already there.
                nameof(UnvalidatedCrewsDb) => LeveeSchema.Isolation(hands, "tenant")
                    + $"alter table {crews} add unique (id, tenant); alter table {hands} add foreign key (crew_id, tenant) references {crews} (id, tenant) not valid;",
                _ => LeveeSchema.Isolation(hands, "tenant") + LeveeSchema.ChildOf(hands, "crew_id", crews, "id", "tenant"),
            };
            await postgres.ExecuteAsync($"""
                create table {crews} (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation(crews, "tenant")}
                create table {hands} (id uuid primary key, crew_id uuid not null references {crews} (id) on delete cascade,
                  tenant text {(context == nameof(NullableCrewsDb) ? "" : "not null")});
                {held}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        void Use<TContext>()
            where TContext : DbContext
        {
            builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<TContext>();
        }
        switch (context)
        {
            case nameof(UnkeyedCrewsDb):
                Use<UnkeyedCrewsDb>();
                break;
            case nameof(SharedCrewsDb):
                Use<SharedCrewsDb>();
                break;
            case nameof(NullableCrewsDb):
                Use<NullableCrewsDb>();
                break;
            default:
                Use<UnvalidatedCrewsDb>();
                break;
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains(refused, failure.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", failure.Message, StringComparison.Ordinal);
    }
    /// <summary>
    /// The shape end to end, two firms: each reads and writes its own staff alone, through the pipeline, and a write of a staffer
    /// under the other firm is refused by the database as well as hidden by it.
    /// </summary>
    [Fact]
    public async Task Two_firms_that_are_their_scopes_each_read_and_write_their_own_staff_alone()
    {
        await A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it("firm_id", null);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<FirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Logging.AddProvider(_logs);
        using var host = builder.Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, globex) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (ada, grace) = (new Member($"ada@{acme}", acme.ToString()), new Member($"grace@{globex}", globex.ToString()));
        Assert.True((await dispatcher.SendAsync(new OpenFirm(acme, "Acme"), ada, Ct)).IsSuccess, Logged);
        Assert.True((await dispatcher.SendAsync(new OpenFirm(globex, "Globex"), grace, Ct)).IsSuccess, Logged);

        await dispatcher.SendAsync(new HireStaffer(acme, acme, "one@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(acme, acme, "two@acme.example"), ada, Ct);
        await dispatcher.SendAsync(new HireStaffer(globex, globex, "one@globex.example"), grace, Ct);
        var across = await dispatcher.SendAsync(new HireStaffer(globex, acme, "spy@globex.example"), grace, Ct);
        var acmes = await dispatcher.SendAsync(new FirmStaff(acme), ada, Ct);
        var globexes = await dispatcher.SendAsync(new FirmStaff(globex), grace, Ct);

        Assert.Equal("probe.no_firm", across.Error?.Code);
        Assert.Equal(["one@acme.example", "two@acme.example"], acmes.Value);
        Assert.Equal(["one@globex.example"], globexes.Value);
        // Past the pipeline, the app's role in Globex's scope can't put a staffer under Acme, nor see Acme's.
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{globex}', true)", app, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using (var seen = new NpgsqlCommand($"select count(*) from firm_staff where firm_id = '{acme}'", app, tx))
        {
            Assert.Equal(0L, await seen.ExecuteScalarAsync(Ct));
        }
        await using var planted = new NpgsqlCommand($"insert into firm_staff (id, firm_id, email) values (gen_random_uuid(), '{acme}', 'planted@globex.example')", app, tx);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => planted.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    /// <summary>
    /// A root that is its scope, its child keyed to it by an equality of the app's own on the id: the id is the scope's own
    /// pair, so the key could hold a child under another tenant's firm, and the start refuses it.
    /// </summary>
    [Fact]
    public async Task A_child_keyed_to_a_root_that_is_its_scope_by_an_equality_of_the_apps_own_is_refused()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", "compared_firms") == 0)
        {
            await postgres.ExecuteAsync($"""
                create function compared_uuid_eq(uuid, uuid) returns boolean language sql immutable as $$ select $1 = $2 $$;
                create function compared_uuid_lt(uuid, uuid) returns boolean language sql immutable as $$ select $1 < $2 $$;
                create function compared_uuid_le(uuid, uuid) returns boolean language sql immutable as $$ select $1 <= $2 $$;
                create function compared_uuid_gt(uuid, uuid) returns boolean language sql immutable as $$ select $1 > $2 $$;
                create function compared_uuid_ge(uuid, uuid) returns boolean language sql immutable as $$ select $1 >= $2 $$;
                create operator public.=^= (leftarg = uuid, rightarg = uuid, function = compared_uuid_eq);
                create operator public.<^< (leftarg = uuid, rightarg = uuid, function = compared_uuid_lt);
                create operator public.<=^ (leftarg = uuid, rightarg = uuid, function = compared_uuid_le);
                create operator public.>^> (leftarg = uuid, rightarg = uuid, function = compared_uuid_gt);
                create operator public.>=^ (leftarg = uuid, rightarg = uuid, function = compared_uuid_ge);
                create operator class compared_uuid_ops for type uuid using btree as
                  operator 1 <^<, operator 2 <=^, operator 3 =^=, operator 4 >=^, operator 5 >^>, function 1 uuid_cmp(uuid, uuid);
                create table compared_firms (id uuid not null, name text not null);
                create unique index compared_firms_id on compared_firms (id compared_uuid_ops);
                {LeveeSchema.Isolation("compared_firms", "id")}
                create table compared_firm_staff (id uuid primary key, firm_id uuid not null references compared_firms (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation("compared_firm_staff", "firm_id")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<ComparedFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<ComparedFirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        Assert.Contains("compared_firm_staff, where Firm's Staff are kept, is keyed to compared_firms by an equality of the app's own on the scope (=^=(uuid,uuid))",
            failure?.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// A root that is its scope (a firm, whose id is the tenant's): its child is isolated on its own key to the root, which is
    /// the root's scope column, so no copy of the scope is kept and the key holds the child to it.
    /// </summary>
    [Theory]
    [InlineData("firm_id", null)]
    [InlineData("id", "own_firm_staff, where Firm's Staff are kept, isn't held by the policies own_firms is")]
    public async Task A_child_of_a_root_that_is_its_scope_is_held_by_its_key_to_it(string childScope, string? refused)
    {
        var (firms, staff) = refused is null ? ("firms", "firm_staff") : ("own_firms", "own_firm_staff");
        if (await postgres.CountAsync("select count(*) from pg_class where relname = $1", firms) == 0)
        {
            await postgres.ExecuteAsync($"""
                create table {firms} (id uuid primary key, name text not null);
                {LeveeSchema.Isolation(firms, "id")}
                create table {staff} (id uuid primary key, firm_id uuid not null references {firms} (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation(staff, childScope)}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        if (refused is null)
        {
            builder.Services.AddDbContext<FirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<FirmsDb>();
        }
        else
        {
            builder.Services.AddDbContext<OwnFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            builder.Services.AddLeveePostgres<OwnFirmsDb>();
        }
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        var failure = await Record.ExceptionAsync(() => host.StartAsync(Ct));

        if (refused is null)
        {
            Assert.Null(failure);
            await host.StopAsync(Ct);
        }
        else
        {
            Assert.Contains(refused, failure?.Message ?? "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Root and child read once a statement, the child's key column named as Levee's function and the alias Postgres prints for
    /// its subquery: mapped to the root's column, the child's policies are the root's.
    /// </summary>
    [Fact]
    public async Task A_child_read_once_a_statement_is_held_by_its_roots_policies_whatever_its_key_column_is_named()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'namesake_firms'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table namesake_firms (id uuid primary key, name text not null);
                {LeveeSchema.Isolation("namesake_firms", "id")}
                {ReadOnce.Alter("levee_scope", "namesake_firms", ReadOnce.Owns("id", ReadOnce.Scope))}
                create table namesake_firm_staff (id uuid primary key, levee_platform uuid not null references namesake_firms (id) on delete cascade, email text not null);
                {LeveeSchema.Isolation("namesake_firm_staff", "levee_platform")}
                {ReadOnce.Alter("levee_scope", "namesake_firm_staff", ReadOnce.Owns("levee_platform", ReadOnce.Scope))}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<NamesakeFirmsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<NamesakeFirmsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }
}

public sealed class Crew : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public List<Hand> Hands { get; private set; } = [];
}

public sealed class Hand
{
    public Guid Id { get; private set; }

    public Guid CrewId { get; private set; }

    public string Tenant { get; private set; } = "";
}

internal abstract class CrewsDb(DbContextOptions options, string crews, string hands) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Crew>(e =>
        {
            e.ToTable(crews);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.HasMany(c => c.Hands).WithOne().HasForeignKey(h => h.CrewId).IsRequired();
        });
        modelBuilder.Entity<Hand>(e =>
        {
            e.ToTable(hands);
            e.Property(h => h.Id).HasColumnName("id");
            e.Property(h => h.CrewId).HasColumnName("crew_id");
            e.Property(h => h.Tenant).HasColumnName("tenant");
        });
    }
}

/// <summary>Its hands isolated as its crews are, but with no key over a crew's id and scope.</summary>
internal sealed class UnkeyedCrewsDb(DbContextOptions<UnkeyedCrewsDb> options) : CrewsDb(options, "unkeyed_crews", "unkeyed_hands");

/// <summary>Its hands keyed to a crew's scope, but shared across scopes where its crews are isolated.</summary>
internal sealed class SharedCrewsDb(DbContextOptions<SharedCrewsDb> options) : CrewsDb(options, "shared_crews", "shared_hands");

/// <summary>Its hands keyed to a crew's scope over a scope column that may be null, which exempts a row from the key.</summary>
internal sealed class NullableCrewsDb(DbContextOptions<NullableCrewsDb> options) : CrewsDb(options, "nullable_crews", "nullable_hands");

/// <summary>Its hands keyed to a crew's scope by a key never validated.</summary>
internal sealed class UnvalidatedCrewsDb(DbContextOptions<UnvalidatedCrewsDb> options) : CrewsDb(options, "unvalidated_crews", "unvalidated_hands");

/// <summary>Its hands held to its crews, as Levee's own policies and key hold a child.</summary>
internal sealed class PolledCrewsDb(DbContextOptions<PolledCrewsDb> options) : CrewsDb(options, "polled_crews", "polled_hands");

public sealed record CrewEvent(string Text);

/// <summary>A crew's hands, each polled on its own.</summary>
internal sealed class CrewHooks : IInboundHook<CrewEvent>, IInboundPoll<CrewEvent>
{
    public Task<Result<InboundPage<CrewEvent>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
        Task.FromResult(Result<InboundPage<CrewEvent>>.Success(new InboundPage<CrewEvent>([], poll.Cursor)));

    public Task<Result<Unit>> DeliverAsync(CrewEvent record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

public sealed class Firm : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Name { get; private set; } = "";

    public List<Staffer> Staff { get; private set; } = [];

    public static Firm Open(Guid id, string name) => new() { Id = id, Name = name };

    public void Hire(Guid id, string email) => Staff.Add(new Staffer(id, Id, email));
}

public sealed class Staffer(Guid id, Guid firmId, string email)
{
    public Guid Id { get; private set; } = id;

    public Guid FirmId { get; private set; } = firmId;

    public string Email { get; private set; } = email;
}

/// <summary>A firm is its tenant: its id is the scope every operation on it runs in.</summary>
[Operation("probe.firm_open", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record OpenFirm(Guid Firm, string Name) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

/// <summary>Hires into <paramref name="Firm"/>, sent in <paramref name="Scope"/>: another's, where row-level security hides the firm.</summary>
[Operation("probe.firm_hire", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.no_firm"])]
public sealed record HireStaffer(Guid Scope, Guid Firm, string Email) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope.ToString();
}

[Operation("probe.firm_staff", "member", Errors = ["probe.no_firm"])]
public sealed record FirmStaff(Guid Firm) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Firm.ToString();
}

public interface IFirms : IRepository<Firm>
{
    void Add(Firm firm);

    Task<Firm?> FindAsync(Guid id, CancellationToken ct);
}

[Adapter]
internal sealed class EfFirms(FirmsDb db) : IFirms
{
    public void Add(Firm firm) => db.Add(firm);

    public Task<Firm?> FindAsync(Guid id, CancellationToken ct) => db.Set<Firm>().SingleOrDefaultAsync(f => f.Id == id, ct);
}

internal sealed class OpenFirmHandler(IFirms firms) : IOperationHandler<OpenFirm, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenFirm operation, OperationContext context, CancellationToken ct)
    {
        firms.Add(Firm.Open(operation.Firm, operation.Name));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

internal sealed class HireStafferHandler(IFirms firms) : IOperationHandler<HireStaffer, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HireStaffer operation, OperationContext context, CancellationToken ct)
    {
        if (await firms.FindAsync(operation.Firm, ct) is not { } firm)
        {
            return Error.NotFound("probe.no_firm", "No such firm here.");
        }
        firm.Hire(context.NewId(), operation.Email);
        return Unit.Value;
    }
}

internal sealed class FirmStaffHandler(IFirms firms) : IOperationHandler<FirmStaff, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(FirmStaff operation, OperationContext context, CancellationToken ct) =>
        await firms.FindAsync(operation.Firm, ct) is { } firm
            ? Result<IReadOnlyList<string>>.Success([.. firm.Staff.Select(s => s.Email).Order(StringComparer.Ordinal)])
            : Error.NotFound("probe.no_firm", "No such firm here.");
}

internal abstract class FirmsBase(DbContextOptions options, string firms, string staff, string firmColumn = "firm_id") : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Firm>(e =>
        {
            e.ToTable(firms);
            e.Property(f => f.Id).HasColumnName("id");
            e.Property(f => f.Name).HasColumnName("name");
            e.HasMany(f => f.Staff).WithOne().HasForeignKey(s => s.FirmId).IsRequired();
        });
        modelBuilder.Entity<Staffer>(e =>
        {
            e.ToTable(staff);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.FirmId).HasColumnName(firmColumn);
            e.Property(s => s.Email).HasColumnName("email");
        });
    }
}

/// <summary>Its staff isolated on their key to the firm, the firm's own scope.</summary>
internal sealed class FirmsDb(DbContextOptions<FirmsDb> options) : FirmsBase(options, "firms", "firm_staff");

/// <summary>Its staff keyed to the firm by an equality of the app's own on the firm's id, which is its scope.</summary>
internal sealed class ComparedFirmsDb(DbContextOptions<ComparedFirmsDb> options) : FirmsBase(options, "compared_firms", "compared_firm_staff");

/// <summary>Its staff keyed to the firm by a column named as Levee's function a policy calls, and the alias Postgres prints for it read once a statement.</summary>
internal sealed class NamesakeFirmsDb(DbContextOptions<NamesakeFirmsDb> options) : FirmsBase(options, "namesake_firms", "namesake_firm_staff", "levee_platform");

/// <summary>Its staff isolated on their own ids, which name no firm.</summary>
internal sealed class OwnFirmsDb(DbContextOptions<OwnFirmsDb> options) : FirmsBase(options, "own_firms", "own_firm_staff");
