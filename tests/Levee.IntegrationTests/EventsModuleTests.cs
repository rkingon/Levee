using Levee.EntityFrameworkCore;
using Levee.Events;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// Product events' drains as a module of Levee's own: its tables' grants to a drain's role are what it declares, given and held
/// to by the same records; its drains declared where the app composes, observed in every process composing them and drained
/// where one works a queue; the owner's replay kept for it however the module comes to be installed.
/// </summary>
public sealed class EventsModuleTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A database of its own, as the fixture's is (the module installed), for what a grant to PUBLIC would change for every test.</summary>
    private async Task<string> OwnerOfAsync(string kind)
    {
        var database = $"{kind}_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(database);
        return new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = database }.ConnectionString;
    }

    private static async Task RunAsync(string connection, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, open);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<bool> HoldsAsync(string owner, string role, string table, string privilege)
    {
        await using var open = new NpgsqlConnection(owner);
        await open.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select has_table_privilege('{role}', '{table}', '{privilege}')", open);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string> NewRoleAsync(string owner)
    {
        var role = $"r_{Guid.CreateVersion7():N}"[..30];
        await RunAsync(owner, $"create role {role} login password 'drain' nosuperuser nobypassrls nocreaterole nocreatedb");
        return role;
    }

    [Fact]
    public async Task A_drains_role_holds_each_privilege_the_module_declares_on_each_of_its_tables_and_none_beyond()
    {
        var owner = await OwnerOfAsync("declared");
        var role = await NewRoleAsync(owner);

        await RunAsync(owner, LeveeSchema.DrainGrants(role));

        var declared = new (string Table, string Privilege, bool Held)[]
        {
            ("public.levee_event_cursor", "SELECT", true), ("public.levee_event_cursor", "INSERT", true), ("public.levee_event_cursor", "UPDATE", true),
            ("public.levee_event_cursor", "DELETE", false), ("public.levee_event_rejected", "SELECT", true), ("public.levee_event_rejected", "INSERT", true),
            ("public.levee_event_rejected", "UPDATE", false), ("public.levee_event_rejected", "DELETE", false), ("public.levee_event_replay", "SELECT", false),
            ("public.levee_module_table", "INSERT", false), ("public.levee_module_table", "UPDATE", false),
        };
        foreach (var (table, privilege, held) in declared)
        {
            Assert.True(held == await HoldsAsync(owner, role, table, privilege), $"{privilege} on {table}");
        }
        Assert.False(await HoldsAsync(owner, "app", "public.levee_module_table", "INSERT"));
        Assert.False(await HoldsAsync(owner, "app", "public.levee_event_cursor", "SELECT"));
    }

    [Fact]
    public async Task An_update_on_rejections_granted_to_the_role_itself_is_taken_back_by_its_grants()
    {
        var owner = await OwnerOfAsync("reset");
        var role = await NewRoleAsync(owner);
        await RunAsync(owner, $"grant update, delete on levee_event_rejected to {role}");

        await RunAsync(owner, LeveeSchema.DrainGrants(role));

        Assert.False(await HoldsAsync(owner, role, "public.levee_event_rejected", "UPDATE"));
        Assert.False(await HoldsAsync(owner, role, "public.levee_event_rejected", "DELETE"));
        Assert.True(await HoldsAsync(owner, role, "public.levee_event_rejected", "INSERT"));
    }

    [Theory]
    [InlineData("update")]
    [InlineData("update (reason)")]
    public async Task An_update_on_rejections_reached_through_PUBLIC_is_refused_and_the_grants_held_before_stay(string update)
    {
        var owner = await OwnerOfAsync("public");
        var role = await NewRoleAsync(owner);
        await RunAsync(owner, LeveeSchema.DrainGrants(role));
        await RunAsync(owner, $"grant {update} on levee_event_rejected to public");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(owner, LeveeSchema.DrainGrants(role)));

        Assert.Contains($"{role} reaches more than the drain's tables allow: levee_event_rejected", refused.MessageText, StringComparison.Ordinal);
        Assert.True(await HoldsAsync(owner, role, "public.levee_event_cursor", "UPDATE"));
    }

    [Fact]
    public async Task An_update_on_the_cursor_reached_through_PUBLIC_is_what_a_drain_may_do()
    {
        var owner = await OwnerOfAsync("cursor");
        var role = await NewRoleAsync(owner);
        await RunAsync(owner, "grant update on levee_event_cursor to public");

        await RunAsync(owner, LeveeSchema.DrainGrants(role));

        Assert.True(await HoldsAsync(owner, role, "public.levee_event_cursor", "UPDATE"));
    }

    [Fact]
    public async Task A_drains_role_in_another_schema_is_granted_that_schemas_module_tables()
    {
        var owner = await OwnerOfAsync("schema");
        var role = await NewRoleAsync(owner);
        var other = $"o{Guid.CreateVersion7():N}"[..20];
        await RunAsync(owner, $"create schema {other};\n{LeveeSchema.Create(other)}\n{LeveeSchema.Modules(LeveeComposition.Modules, other)}");

        await RunAsync(owner, LeveeSchema.DrainGrants(role, other));

        Assert.True(await HoldsAsync(owner, role, $"{other}.levee_event_cursor", "UPDATE"));
        Assert.False(await HoldsAsync(owner, role, $"{other}.levee_event_rejected", "UPDATE"));
        Assert.False(await HoldsAsync(owner, role, "public.levee_event_cursor", "SELECT"));
    }

    [Fact]
    public async Task A_replay_asked_where_no_drain_kept_rejections_asks_nothing_and_one_a_newer_module_keeps_is_refused()
    {
        var empty = $"replay_{Guid.CreateVersion7():N}";
        await postgres.ExecuteAsync($"create database {empty}");
        var core = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = empty }.ConnectionString;
        // What an app's migrations run on an empty database: Levee's schema, then a replay, before the module is installed.
        await RunAsync(core, LeveeSchema.Create());
        await RunAsync(core, LeveeSchema.ReplayRejected("warehouse"));
        await using (var open = new NpgsqlConnection(core))
        {
            await open.OpenAsync(Ct);
            await using var read = new NpgsqlCommand("select to_regclass('public.levee_event_replay') is null and to_regclass('public.levee_event_rejected') is null", open);
            Assert.True((bool)(await read.ExecuteScalarAsync(Ct))!);
        }

        var newer = await OwnerOfAsync("newer");
        await RunAsync(newer, """
            insert into levee_event_rejected (drain, event_id, source, reason, event) values ('warehouse', 'e1', 'committed', 'refused', '{}');
            update levee_module set version = 99 where name = 'events';
            """);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(newer, LeveeSchema.ReplayRejected("warehouse")));

        Assert.Contains("Levee's events module in public is from a newer release than this one", refused.MessageText, StringComparison.Ordinal);
        await using var kept = new NpgsqlConnection(newer);
        await kept.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from levee_event_replay", kept);
        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
    }

    private HostApplicationBuilder Composed(RecordingDrain sink, string name, Action<IServiceCollection> oxbow, bool oxbowFirst = false,
        Action<HostApplicationBuilder, DrainOptions>? connect = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        if (oxbowFirst)
        {
            oxbow(builder.Services);
        }
        builder.Services.AddLeveeOperations(builder.Configuration, o => o.Events(e => e.Drain(name, EventsFrom.Now, _ => sink, d =>
        {
            if (connect is null)
            {
                d.ConnectionString = postgres.Drain;
            }
            else
            {
                connect(builder, d);
            }
            d.ObservedFlush = TimeSpan.FromMilliseconds(50);
        })));
        if (!oxbowFirst)
        {
            oxbow(builder.Services);
        }
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drain_is_scheduled_where_the_process_works_a_queue_whichever_it_composes_first(bool oxbowFirst)
    {
        static IEnumerable<string> Scheduled(HostApplicationBuilder builder) =>
            builder.Services.BuildServiceProvider().GetRequiredService<IOptions<OxbowOptions>>().Value.PeriodicJobs
                .Select(j => j.Name ?? "").Where(n => n.StartsWith("levee-events:", StringComparison.Ordinal));
        var name = $"d{Guid.CreateVersion7():N}";

        var working = Composed(new RecordingDrain(), name,
            s => s.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 1 }).AddLeveeJobs(), oxbowFirst);
        var idle = Composed(new RecordingDrain(), name, s => s.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs(), oxbowFirst);
        var enqueuing = Composed(new RecordingDrain(), name, s => s.AddLeveeOxbow(null).AddLeveeJobs(), oxbowFirst);

        Assert.Equal([$"levee-events:{name}"], Scheduled(working));
        Assert.Empty(Scheduled(idle));
        Assert.Empty(Scheduled(enqueuing));
    }

    [Fact]
    public async Task A_process_that_adds_no_jobs_of_levees_still_sends_its_drains_what_it_observes()
    {
        var (sink, name) = (new RecordingDrain(), $"d{Guid.CreateVersion7():N}");
        var tenant = $"t{Guid.CreateVersion7():N}";
        using var host = Composed(sink, name, s => s.AddLeveeOxbow(null)).Build();
        await host.StartAsync(Ct);
        try
        {
            Assert.Null(host.Services.GetService<DrainEventsWorker>());

            await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ListNotes(tenant), new Member($"ada@{tenant}", tenant), Ct);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!sink.Events.Any(e => e.Scope == tenant) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, Ct);
            }
            Assert.Contains(sink.Batches, b => b.Source == ProductEventSource.Observed && b.Events.Any(e => e.Scope == tenant));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    /// <summary>
    /// A drain's start as its role: one the owner's deploy never granted, or granted but for its policy on one table, or a
    /// policy of that name that no longer reads every row, is refused naming the grants; one whose function the owner's
    /// install didn't leave, the install; one another's restrictive policy narrows, that policy; the app's own role, a role
    /// of the drain's own.
    /// </summary>
    [Theory]
    [InlineData("never granted")]
    [InlineData("a policy dropped")]
    [InlineData("a policy narrowed")]
    [InlineData("a function gone")]
    [InlineData("a restrictive policy")]
    [InlineData("the app's role")]
    public async Task A_drain_whose_role_lacks_the_drains_grants_is_refused_at_start_naming_the_step_that_gives_them(string state)
    {
        var role = $"r_{Guid.CreateVersion7():N}"[..30];
        var owner = state is "a function gone" or "a restrictive policy" ? await OwnerOfAsync("own") : postgres.Owner;
        await RunAsync(postgres.Owner, $"{LeveeSchema.Roles(role)}\nalter role {role} password 'drain';");
        await RunAsync(owner, state switch
        {
            "never granted" or "the app's role" => "select 1",
            "a policy dropped" => $"{LeveeSchema.DrainGrants(role)}\ndrop policy levee_drain_{role} on levee_audit_aggregate;",
            "a policy narrowed" => $"{LeveeSchema.DrainGrants(role)}\nalter policy levee_drain_{role} on levee_audit_aggregate using (false);",
            "a function gone" => $"{LeveeSchema.DrainGrants(role)}\ndrop function levee_event_replay_take(text, text, integer);",
            _ => $"{LeveeSchema.DrainGrants(role)}\ncreate policy hidden on levee_audit as restrictive for select to {role} using (scope <> 'hidden');",
        });
        var connection = state == "the app's role" ? postgres.App
            : new NpgsqlConnectionStringBuilder(owner) { Username = role, Password = "drain" }.ConnectionString;
        var name = $"d{Guid.CreateVersion7():N}";
        using var host = Composed(new RecordingDrain(), name, s => s.AddLeveeOxbow(null), connect: (_, d) => d.ConnectionString = connection).Build();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        var app = new NpgsqlConnectionStringBuilder(postgres.App).Username;
        Assert.Contains(state switch
        {
            "never granted" => $"The drain {name} connects as {role}, which lacks what the drains' grants give it (usage on schema public)",
            "a policy dropped" or "a policy narrowed" =>
                $"The drain {name} connects as {role}, which lacks what the drains' grants give it (its policy levee_drain_{role} on public.levee_audit_aggregate)",
            "a function gone" => $"The drain {name} reads Levee's schema public, where public.levee_event_replay_take(text, text, integer) isn't there",
            "a restrictive policy" => $"The drain {name} connects as {role}, and a restrictive policy applies to it on the audit (hidden on levee_audit)",
            _ => $"The drain {name} connects as {app}, the app's runtime role,",
        }, refused.Message, StringComparison.Ordinal);
        if (state is "never granted" or "a policy dropped" or "a policy narrowed")
        {
            Assert.Contains($"Fix: in the Tool, make the role with the app's, LeveeSchema.Roles(<yourAppRole>, <yourJobsRole>, \"{role}\"), and grant the drains "
                + "the app declares, LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins", refused.Message, StringComparison.Ordinal);
            Assert.Contains($"LeveeSchema.DrainGrants(\"{role}\", \"public\")", refused.Message, StringComparison.Ordinal);
        }
        Assert.Contains(state switch
        {
            "a function gone" => "run LeveeSchema.Modules(LeveeComposition.Modules) there",
            "a restrictive policy" => "Fix: as the owner, drop the policy",
            _ => "LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)",
        }, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_drain_whose_login_is_unset_is_refused_at_start_naming_its_login_and_the_fixtures_option()
    {
        var name = $"d{Guid.CreateVersion7():N}";
        using var host = Composed(new RecordingDrain(), name, s => s.AddLeveeOxbow(null), connect: (builder, d) =>
            d.DataSource = _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "drain")).Build();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains($"The drain {name}'s data source can't be made, so it couldn't place its cursor or read the audit: ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Postgres:Logins:drain:Username", refused.Message, StringComparison.Ordinal);
        Assert.Contains("in a pipeline test, LeveePostgresOptions.Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>) makes and grants each drain's role", refused.Message, StringComparison.Ordinal);
    }
}
