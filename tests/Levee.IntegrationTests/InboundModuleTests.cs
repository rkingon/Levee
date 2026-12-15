using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// A vendor's deliveries as a module of Levee's own: its schema installed by the owner's module step and granted by the grants
/// alone, its jobs read from the sources however late they're registered, its start checks its own, a held root refused over a partition alone.
/// </summary>
public sealed class InboundModuleTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IServiceCollection Composed(IServiceCollection services) =>
        services.AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Sample:BannedWords", "none")]).Build());

    private static IServiceCollection Jobs(IServiceCollection services, params string[] queues)
    {
        services.AddLeveeOxbow(_ => null!, o =>
        {
            foreach (var queue in queues)
            {
                o.Queues[queue] = new QueueOptions { MaxWorkers = 1 };
            }
        }).AddLeveeJobs();
        return services;
    }

    private static IServiceCollection Polled(IServiceCollection services) =>
        services.AddLeveeInbound<CrewHooks, CrewEvent>("crews", o =>
        {
            o.PollFrom<Crew>();
            o.PolledBy<CrewHooks>(TimeSpan.FromMinutes(5));
        });

    private static IReadOnlyList<string> Scheduled(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        return [.. provider.GetRequiredService<IOptions<OxbowOptions>>().Value.PeriodicJobs.Select(j => j.Name).OfType<string>().Where(n => n.StartsWith("levee_inbound", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    /// <summary>A source registered before or after the composition and Levee's jobs is scheduled alike: read as Oxbow's options are made.</summary>
    [Fact]
    public void A_sources_poll_is_scheduled_whether_its_registered_before_or_after_the_module_and_the_jobs()
    {
        var after = new ServiceCollection();
        Polled(Jobs(Composed(after), "default"));
        var before = new ServiceCollection();
        Composed(Jobs(Polled(before), "default"));

        Assert.Equal(["levee_inbound_poll:crews", "levee_inbound_settle"], Scheduled(after));
        Assert.Equal(["levee_inbound_poll:crews", "levee_inbound_settle"], Scheduled(before));
    }

    /// <summary>A poll job names its root by its name, or, unnamed, the source's only one; a name it doesn't give a root is none.</summary>
    [Fact]
    public void A_poll_job_finds_its_root_by_name_or_as_the_only_one()
    {
        var services = Polled(new ServiceCollection());
        services.AddLeveeInbound<MultiHooks, HookBody>("multi", o =>
        {
            o.ConnectFrom<ProjectLine, HookKey>("projects", [l => l.KeyA], k => k.Secret, InboundKeyText.StandardWebhooks);
            o.ConnectFrom<SiteLine, HookKey>("sites", [l => l.KeyA], k => k.Secret, InboundKeyText.StandardWebhooks);
            o.PolledBy<MultiPoll>(TimeSpan.FromHours(1));
        });
        using var provider = services.BuildServiceProvider();
        var sources = provider.GetServices<InboundSource>().ToDictionary(s => s.Name);

        Assert.Equal(typeof(Crew), sources["crews"].PolledRoot(null)?.Type);
        Assert.Null(sources["crews"].PolledRoot("others"));
        Assert.Equal(typeof(SiteLine), sources["multi"].PolledRoot("sites")?.Type);
        Assert.Null(sources["multi"].PolledRoot(null));
    }

    /// <summary>A process that works no queue enqueues alone: it keeps what a webhook brings, and schedules none of the inbox's work.</summary>
    [Fact]
    public void A_process_that_works_no_queue_accepts_and_schedules_nothing()
    {
        var services = Polled(Jobs(Composed(new ServiceCollection())));

        Assert.Empty(Scheduled(services));
        Assert.Single(services, d => d.ServiceType == typeof(IInboundQueue));
        Assert.Contains(services, d => d.ServiceType == typeof(IWebhookAcceptor));
        Assert.Contains(services, d => d.ServiceType == typeof(IInboundDriver));
    }

    /// <summary>Levee's jobs added twice register the module's workers once.</summary>
    [Fact]
    public void Levees_jobs_added_twice_register_the_inbox_once()
    {
        var services = Composed(new ServiceCollection());
        Jobs(services, "default");
        services.AddLeveeOxbow(_ => null!).AddLeveeJobs();

        Assert.Single(services, d => d.ServiceType == typeof(IInboundQueue));
    }

    /// <summary>Core's stand-in and the module's deliveries, registered in either order, leave the module's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_modules_deliveries_take_cores_refusals_place_whichever_registers_first(bool coreFirst)
    {
        var services = new ServiceCollection();
        void Core() => services.TryAddScoped<IInboundDeliveries, UncomposedInboundDeliveries>();
        if (coreFirst)
        {
            Core();
        }
        new InboundModule().Register(services, null, new LeveeOptions());
        if (!coreFirst)
        {
            Core();
        }

        Assert.Equal(typeof(PostgresInboundDeliveries), Assert.Single(services, d => d.ServiceType == typeof(IInboundDeliveries)).ImplementationType);
    }

    [Fact]
    public void A_held_sockets_times_follow_its_term()
    {
        var held = Assert.Single(new ServiceCollection().AddLeveeInbound<SocketHooks, HookBody>("sockets", o =>
        {
            o.HoldFrom<ProjectLine>(where: l => l.Enabled);
            o.HeldBy<IProjectSocket>(TimeSpan.FromHours(1), "sockets");
        }).BuildServiceProvider().GetServices<InboundSource>());

        // A quarter of the term, from a second to 30; a lease never past the term; a holder's job outlives its term by two leases.
        Assert.Equal(TimeSpan.FromSeconds(30), InboundSocketHolder.Supervision(held));
        Assert.Equal(TimeSpan.FromMinutes(1), InboundSocketHolder.Lease(held));
        Assert.Equal(TimeSpan.FromMinutes(62), InboundSocketHolder.Timeout(held));
    }

    [Fact]
    public void A_webhook_and_a_poll_name_one_event_with_one_key()
    {
        var body = "{\"id\":\"h1\"}"u8.ToArray();

        Assert.Equal(("vendor", "h1"), InboxEntry.Key("h1", body, byBody: false));
        Assert.Equal("body_hash", InboxEntry.Key("h1", body, byBody: true).Kind);
        Assert.Equal("body_hash", InboxEntry.Key(null, body, byBody: false).Kind);
    }

    /// <summary>The roots are read through the operation's context, which only Levee's Postgres store registers.</summary>
    [Fact]
    public async Task A_source_over_roots_with_no_store_to_read_them_doesnt_start()
    {
        var services = Polled(Composed(new ServiceCollection()));
        await using var provider = services.BuildServiceProvider();

        var problems = await InboundAtStart.Instance.ProblemsAsync(provider, Ct);

        Assert.Contains(problems, p => p.StartsWith("The inbound sources crews (Crew) connect from an aggregate root, but no store", StringComparison.Ordinal));
    }

    /// <summary>
    /// The module's functions are the grants' to give: the app's role runs each it records after the grants, one revoked is given
    /// back, and its tables and private helpers stay out of the role's reach.
    /// </summary>
    [Fact]
    public async Task The_grants_give_the_app_role_the_inboxs_functions_it_records_and_nothing_else_of_it()
    {
        var name = $"inbound_grants_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        var recorded = (await ColumnAsync(owner, "select function from levee_module_function where module = 'inbound' and role = 'runtime' order by function")).ToHashSet(StringComparer.Ordinal);
        string[] declared = [.. new InboundSchema().Functions("public").Select(f => f.Signature)];

        Assert.Equal(declared.Order(StringComparer.Ordinal), recorded.Order(StringComparer.Ordinal));
        Assert.Contains("public.levee_inbound_poll_due(regclass, text, text, text[], text[], text[], text[], interval)", recorded);
        await ExecuteAsync(owner, $"revoke execute on function {InboundSchema.HolderAccept("public")} from app;");
        Assert.Equal(false, await ScalarAsync(owner, $"select has_function_privilege('app', '{InboundSchema.HolderAccept("public")}', 'execute')"));

        await ExecuteAsync(owner, LeveeSchema.Grants("app"));

        Assert.Equal(0L, await ScalarAsync(owner, $"""
            select count(*) from unnest(array['{string.Join("', '", declared)}']) f where not has_function_privilege('app', f::regprocedure, 'execute')
            """));
        Assert.Equal(0L, await ScalarAsync(owner, """
            select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'public' and c.relkind = 'r' and c.relname like 'levee\_inbound%'
              and has_table_privilege('app', c.oid, 'select, insert, update, delete')
            """));
        Assert.Equal(0L, await ScalarAsync(owner, $"""
            select count(*) from pg_proc p join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'public' and p.proname like 'levee\_inbound%' and has_function_privilege('app', p.oid, 'execute')
              and not (p.oid = any (array['{string.Join("', '", declared)}']::regprocedure[]))
            """));
    }

    /// <summary>Core's own schema, run alone, makes no inbox: the module's install does, where the app composes it.</summary>
    [Fact]
    public async Task Cores_schema_alone_makes_no_inbox()
    {
        var name = $"inbound_core_{Guid.CreateVersion7():N}";
        await ExecuteAsync(postgres.Owner, $"create database {name}");
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await ExecuteAsync(owner, LeveeSchema.Sql);

        Assert.Equal(0L, await ScalarAsync(owner, "select count(*) from pg_class where relname like 'levee\\_inbound%'"));
        Assert.Equal(0L, await ScalarAsync(owner, "select count(*) from pg_proc where proname like 'levee\\_inbound%'"));

        await ExecuteAsync(owner, PostgresFixture.Modules);

        Assert.Equal(InboundSchema.Version, await ScalarAsync(owner, "select version from levee_module where name = 'inbound'"));
        Assert.Equal(true, await ScalarAsync(owner, "select to_regclass('public.levee_inbound') is not null and to_regclass('public.levee_inbound_socket') is not null"));
    }

    /// <summary>
    /// A root whose table is held by holder over its scope's isolation starts, bound to each row's holder; one held over a
    /// partition's is refused, its holder could write in none of the partition's subscopes; one whose policies are only like
    /// Levee's is still no isolation, said as it was.
    /// </summary>
    [Fact]
    public async Task A_root_held_by_holder_starts_over_a_scope_and_is_refused_over_a_partition_and_one_with_a_policy_of_its_own_as_unisolated()
    {
        await postgres.ExecuteAsync("""
            create table if not exists held_crews (id uuid primary key, tenant text not null, agent text);
            create table if not exists held_hands (id uuid primary key, crew_id uuid not null, tenant text not null);
            create table if not exists partitioned_crews (id uuid primary key, tenant text not null, agent text);
            create table if not exists partitioned_hands (id uuid primary key, crew_id uuid not null, tenant text not null);
            create table if not exists loose_crews (id uuid primary key, tenant text not null);
            create table if not exists loose_hands (id uuid primary key, crew_id uuid not null, tenant text not null);
            """);
        await postgres.ExecuteAsync($"""
            {LeveeSchema.Isolation("held_crews", "tenant")}
            {LeveeSchema.HolderIsolation("held_crews", "agent")}
            {LeveeSchema.PartitionIsolation("partitioned_crews", "tenant")}
            {LeveeSchema.HolderIsolation("partitioned_crews", "agent")}
            alter table loose_crews enable row level security;
            alter table loose_crews force row level security;
            drop policy if exists mine on loose_crews;
            create policy mine on loose_crews using (tenant = current_setting('levee.scope', true));
            grant select, insert, update, delete on held_crews, held_hands, partitioned_crews, partitioned_hands, loose_crews, loose_hands to app;
            """);

        var held = await ProblemsAsync<HeldCrewsDb>();
        var partitioned = await ProblemsAsync<PartitionedCrewsDb>();
        var loose = await ProblemsAsync<LooseCrewsDb>();

        Assert.DoesNotContain(held, p => p.Contains("The inbound source crews", StringComparison.Ordinal));
        Assert.Contains(partitioned, p => p.StartsWith("The inbound source crews connects from Crew, whose table", StringComparison.Ordinal)
            && p.Contains("partitioned_crews", StringComparison.Ordinal) && p.Contains("is isolated by partition and held by holder in agent", StringComparison.Ordinal));
        Assert.DoesNotContain(partitioned, p => p.Contains("isn't isolated as Levee's own policies", StringComparison.Ordinal));
        Assert.Contains(loose, p => p.StartsWith("The inbound source crews connects from Crew, but its table", StringComparison.Ordinal)
            && p.Contains("loose_crews", StringComparison.Ordinal) && p.Contains("isn't isolated", StringComparison.Ordinal));
        Assert.DoesNotContain(loose, p => p.Contains("held by holder", StringComparison.Ordinal));
    }

    private async Task<List<string>> ProblemsAsync<TContext>()
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<TContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        Polled(builder.Services);
        using var host = builder.Build();
        var problems = new List<string>();
        foreach (var check in host.Services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(host.Services, Ct));
        }
        return problems;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<List<string>> ColumnAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            values.Add(reader.GetString(0));
        }
        return values;
    }
}

/// <summary>Its crews held by holder, inside their scope's isolation: each delivery bound to its row's holder.</summary>
internal sealed class HeldCrewsDb(DbContextOptions<HeldCrewsDb> options) : CrewsDb(options, "held_crews", "held_hands");

/// <summary>Its crews held by holder inside their partition's isolation: no holder writes in a partition's subscopes.</summary>
internal sealed class PartitionedCrewsDb(DbContextOptions<PartitionedCrewsDb> options) : CrewsDb(options, "partitioned_crews", "partitioned_hands");

/// <summary>Its crews under a policy of the table's own, only like Levee's.</summary>
internal sealed class LooseCrewsDb(DbContextOptions<LooseCrewsDb> options) : CrewsDb(options, "loose_crews", "loose_hands");
