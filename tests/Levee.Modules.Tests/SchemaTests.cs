using Levee.EntityFrameworkCore;
using Levee.Fixtures.Tally;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.Modules.Tests;

/// <summary>
/// A module's part of the database as the owner's deploy step installs it, after Levee's own, and as the app's role, a drain's
/// role and the Host's start find it: installed once whatever runs it again, never downgraded, kept through each grants' reset,
/// and refused at the start where it isn't what the package needs.
/// </summary>
public sealed class SchemaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LeveePostgres> StartAsync(IReadOnlyList<LeveeModule> modules, string schema = "public") =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = modules,
            DrainRole = "drain",
            Schema = schema,
        }, Ct);

    private sealed class Declaring(ModuleTable table) : LeveeModule, ISchemaModule
    {
        internal override string Name => "declaring";

        internal override int SchemaVersion => 1;

        ModuleSchema ISchemaModule.Schema => new Declared(table);

        private sealed class Declared(ModuleTable table) : ModuleSchema
        {
            public override string Install(string schema) => "";

            public override IReadOnlyList<ModuleTable> GrantedTables(string schema) => [table];
        }
    }

    [Theory]
    [InlineData(true, "public.levee_declared", 1, "for the runtime role")]
    [InlineData(false, "levee_declared", 1, "isn't a table as a module declares one")]
    [InlineData(false, "public.levee_declared", 0, "with no privilege")]
    public void A_table_a_module_declares_is_a_drains_schema_qualified_and_granted_something(bool runtime, string table, int privileges, string refusal)
    {
        var declared = new ModuleTable(runtime ? ModuleRole.Runtime : ModuleRole.Drain, table, (TablePrivileges)privileges);

        var refused = Assert.Throws<ArgumentException>(() => LeveeSchema.Modules([new Declaring(declared)]));

        Assert.Contains(refusal, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_a_module_declares_is_recorded_with_each_privilege_postgres_names()
    {
        var sql = LeveeSchema.Modules([new Declaring(new ModuleTable(ModuleRole.Drain, "public.levee_declared", TablePrivileges.Select | TablePrivileges.Update))]);

        Assert.Contains("insert into public.levee_module_table (module, role, relation, privileges) values ('declaring', 'drain', 'public.levee_declared', array['SELECT', 'UPDATE']);",
            sql, StringComparison.Ordinal);
    }

    private static IHost Host(LeveePostgres postgres)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<TallyDb>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static async Task<T> ScalarAsync<T>(string connection, string sql)
    {
        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, open);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string> RefusedAsync(string connection, string sql) =>
        Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => ScalarAsync<object>(connection, sql))).SqlState;

    private static Member Of(string tenant) => new("ada", tenant);

    [Fact]
    public async Task Installed_and_granted_the_Host_starts_and_each_tenant_reads_its_own_tally_through_the_modules_function()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);
        using var host = Host(postgres);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (a, b) = ($"a-{Guid.NewGuid():N}", $"b-{Guid.NewGuid():N}");

        foreach (var (tenant, body) in new[] { (a, "one"), (a, "two"), (b, "three") })
        {
            Assert.True((await dispatcher.SendAsync(new NoteTally(Guid.CreateVersion7(), tenant, body), Of(tenant), Ct)).IsSuccess);
        }

        Assert.Equal(2, (await dispatcher.SendAsync(new CountTally(a), Of(a), Ct)).Value);
        Assert.Equal(1, (await dispatcher.SendAsync(new CountTally(b), Of(b), Ct)).Value);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Each_role_reaches_the_modules_tables_only_through_the_functions_granted_to_it()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);

        Assert.Equal(2, await ScalarAsync<int>(postgres.App, "select public.levee_module_version('tally')"));
        Assert.Equal("42501", await RefusedAsync(postgres.App, "select count(*) from public.levee_tally_tally"));
        Assert.Equal("42501", await RefusedAsync(postgres.App, "select public.levee_tally_drained()"));
        Assert.Equal("42501", await RefusedAsync(postgres.App, "select count(*) from public.levee_module"));
        Assert.Equal(0L, await ScalarAsync<long>(postgres.Drain!, "select public.levee_tally_drained()"));
        Assert.Equal("42501", await RefusedAsync(postgres.Drain!, "select count(*) from public.levee_tally_tally"));
        Assert.Equal("42501", await RefusedAsync(postgres.Drain!, "select public.levee_tally_count()"));
    }

    [Fact]
    public async Task The_roles_grants_run_again_give_back_the_modules_functions_their_reset_took()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);

        await postgres.ExecuteAsync($"{LeveeSchema.Grants("app")}\n{LeveeSchema.DrainGrants("drain")}", Ct);

        Assert.True(await ScalarAsync<bool>(postgres.App, "select has_function_privilege('public.levee_tally_count()', 'execute')"));
        Assert.True(await ScalarAsync<bool>(postgres.Drain!, "select has_function_privilege('public.levee_tally_drained()', 'execute')"));
        Assert.False(await ScalarAsync<bool>(postgres.App, "select has_function_privilege('public.levee_tally_drained()', 'execute')"));
    }

    [Fact]
    public async Task Run_again_the_install_changes_nothing()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);

        await postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct);
        await postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct);

        Assert.Equal(2, await ScalarAsync<int>(postgres.Owner, "select version from public.levee_module where name = 'tally'"));
        Assert.Equal(2L, await ScalarAsync<long>(postgres.Owner, "select count(*) from public.levee_module_function where module = 'tally'"));
        Assert.Equal(1L, await ScalarAsync<long>(postgres.Owner,
            "select count(*) from pg_policy where polrelid = 'public.levee_tally_note'::regclass"));
    }

    [Fact]
    public async Task An_older_installation_is_upgraded_with_its_rows_kept()
    {
        await using var postgres = await StartAsync([new TallyModule(1)]);
        var tenant = $"a-{Guid.NewGuid():N}";
        await using (var provider = Provider(postgres))
        {
            Assert.True((await provider.GetRequiredService<Dispatcher>().SendAsync(new NoteTally(Guid.CreateVersion7(), tenant, "kept"), Of(tenant), Ct)).IsSuccess);
        }

        await postgres.ExecuteAsync($"{LeveeSchema.Modules(LeveeComposition.Modules)}\n{LeveeSchema.Grants("app")}\n{LeveeSchema.DrainGrants("drain")}", Ct);

        await using (var provider = Provider(postgres))
        {
            Assert.Equal(1, (await provider.GetRequiredService<Dispatcher>().SendAsync(new CountTally(tenant), Of(tenant), Ct)).Value);
        }
        Assert.Equal(1L, await ScalarAsync<long>(postgres.Drain!, "select public.levee_tally_drained()"));
    }

    [Fact]
    public async Task An_older_packages_install_over_a_newer_schema_is_refused_before_anything_changes()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Modules([new TallyModule(1)]), Ct));

        Assert.Contains("Levee's module tally in public is from a newer release than this one (its schema version 2, this package's 1)", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal(2, await ScalarAsync<int>(postgres.Owner, "select version from public.levee_module where name = 'tally'"));
        Assert.Equal(1L, await ScalarAsync<long>(postgres.Owner, "select count(*) from public.levee_module_function where function = 'public.levee_tally_drained()'"));
    }

    [Fact]
    public async Task Two_owners_installing_at_once_take_turns_and_the_newer_release_stands()
    {
        await using var postgres = await StartAsync([]);

        // The older one, waiting its turn, finds the newer installed and is refused; first, it's upgraded over.
        async Task Older()
        {
            try
            {
                await postgres.ExecuteAsync(LeveeSchema.Modules([new TallyModule(1)]), Ct);
            }
            catch (PostgresException refused) when (refused.MessageText.Contains("newer release", StringComparison.Ordinal))
            {
            }
        }
        await Task.WhenAll(Older(), postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct));

        Assert.Equal(2, await ScalarAsync<int>(postgres.Owner, "select version from public.levee_module where name = 'tally'"));
        Assert.Equal(1L, await ScalarAsync<long>(postgres.Owner, "select count(*) from public.levee_module_function where function = 'public.levee_tally_drained()'"));
    }

    [Fact]
    public async Task An_older_install_waiting_on_a_newer_ones_lock_is_refused_once_it_commits()
    {
        await using var postgres = await StartAsync([]);
        await using var newer = new NpgsqlConnection(postgres.Owner);
        await newer.OpenAsync(Ct);
        await using var transaction = await newer.BeginTransactionAsync(Ct);
        await using (var install = new NpgsqlCommand(LeveeSchema.Modules(LeveeComposition.Modules), newer, transaction))
        {
            await install.ExecuteNonQueryAsync(Ct);
        }

        var older = postgres.ExecuteAsync(LeveeSchema.Modules([new TallyModule(1)]), Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        Assert.False(older.IsCompleted);
        await transaction.CommitAsync(Ct);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => older);
        Assert.Contains("from a newer release than this one", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal(2, await ScalarAsync<int>(postgres.Owner, "select version from public.levee_module where name = 'tally'"));
    }

    [Fact]
    public async Task A_recorded_function_since_dropped_grants_nothing_and_a_PUBLIC_executable_definer_is_still_refused()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);

        await postgres.ExecuteAsync($"drop function public.levee_tally_drained();\n{LeveeSchema.Grants("app")}\n{LeveeSchema.DrainGrants("drain")}", Ct);
        await postgres.ExecuteAsync("grant execute on function public.levee_tally_count() to public;", Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants("app"), Ct));

        Assert.Contains("levee_tally_count() (security definer)", refused.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_install_leaves_nothing_of_it()
    {
        await using var postgres = await StartAsync([]);

        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync($"{LeveeSchema.Modules(LeveeComposition.Modules)}\nselect 1 / 0;", Ct));

        Assert.Equal(0L, await ScalarAsync<long>(postgres.Owner, "select count(*) from public.levee_module"));
        Assert.False(await ScalarAsync<bool>(postgres.Owner, "select to_regclass('public.levee_tally_note') is not null"));
    }

    [Fact]
    public async Task An_installation_that_records_no_modules_is_refused_with_the_upgrade()
    {
        await using var postgres = await StartAsync([]);
        await postgres.ExecuteAsync("drop table public.levee_module_function; drop table public.levee_module_table; drop table public.levee_module cascade;", Ct);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Modules(LeveeComposition.Modules), Ct));

        Assert.Contains("records no modules", refused.MessageText, StringComparison.Ordinal);
        Assert.StartsWith("Fix: as the owner, run LeveeSchema.Upgrade", refused.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Installed_in_a_schema_of_its_own_the_module_is_recorded_and_granted_there()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules, schema: "levee");

        Assert.Equal(2, await ScalarAsync<int>(postgres.App, "select levee.levee_module_version('tally')"));
        Assert.True(await ScalarAsync<bool>(postgres.App, "select has_function_privilege('levee.levee_tally_count()', 'execute')"));
        Assert.True(await ScalarAsync<bool>(postgres.Drain!, "select has_function_privilege('levee.levee_tally_drained()', 'execute')"));
    }

    [Fact]
    public async Task The_start_refuses_a_module_never_installed()
    {
        await using var postgres = await StartAsync([]);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(PostgresChecks.ModuleNotInstalled.Format("tally", "public"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_refuses_a_module_where_Levees_schema_has_no_module_version_reader()
    {
        await using var postgres = await StartAsync([]);
        await postgres.ExecuteAsync("drop function public.levee_module_version(text);", Ct);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(PostgresChecks.ModuleNotInstalled.Format("tally", "public"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_refuses_a_module_whose_version_the_runtime_role_cant_read()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);
        await postgres.ExecuteAsync("revoke execute on function public.levee_module_version(text) from app;", Ct);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(PostgresChecks.ModuleUngranted.Format("tally", "public.levee_module_version(text)"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_refuses_a_module_installed_by_an_older_package()
    {
        await using var postgres = await StartAsync([new TallyModule(1)]);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(PostgresChecks.ModuleOlder.Format("tally", "public", 1, 2), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_refuses_a_modules_function_the_runtime_role_isnt_granted()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);
        await postgres.ExecuteAsync("revoke execute on function public.levee_tally_count() from app;", Ct);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(PostgresChecks.ModuleUngranted.Format("tally", "public.levee_tally_count()"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_refuses_what_the_modules_own_check_finds()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);
        await postgres.ExecuteAsync("drop trigger levee_tally_tallied on public.levee_tally_note;", Ct);
        using var host = Host(postgres);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("The tally's notes aren't tallied.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_never_started_runs_the_modules_isolation_check_before_its_first_operation()
    {
        await using var postgres = await StartAsync(LeveeComposition.Modules);
        await postgres.ExecuteAsync("grant select on public.levee_tally_tally to app;", Ct);
        await using var provider = Provider(postgres);
        await using var scope = provider.CreateAsyncScope();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>()
                .BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        });

        Assert.Contains("The app's role reads levee_tally_tally", refused.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Provider(LeveePostgres postgres)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddLeveeOperations();
        services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveePostgres<TallyDb>();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        return services.BuildServiceProvider();
    }
}
