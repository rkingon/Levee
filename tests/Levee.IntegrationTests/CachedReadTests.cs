using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>
/// A [Cached] read against Postgres, as the runtime role: its result kept until a write in its partition commits, the
/// generation moved by the audit's trigger in the write's own transaction, and nothing of it the role can reach but its own.
/// </summary>
public sealed class CachedReadTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddDataProtection();
        services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant(string? mode = null)
    {
        var tenant = $"t{Guid.NewGuid():N}";
        var scope = mode is null ? tenant : WorkScope.Partitioned(tenant, mode);
        return (scope, new Member($"ada@{tenant}", scope));
    }

    private async Task<(int Count, string Cache)> CountAsync(Dispatcher dispatcher, string tenant, Member member, Traced traced)
    {
        using var root = Traced.Root();
        var counted = await dispatcher.SendAsync(new CountNotes(tenant), member, Ct);
        var span = Assert.Single(traced.InTrace(root.TraceId), s => s.DisplayName == "notes.count");
        return (counted.Value, span.GetTagItem("levee.read_cache") as string ?? "none");
    }

    private Task<long> GenerationAsync(string partition) =>
        postgres.CountAsync($"select coalesce(sum(writes), 0)::bigint from {LeveeSchema.ReadGenerationTable} where partition = $1", partition);

    [Fact]
    public async Task A_kept_count_is_answered_until_a_note_in_the_tenant_commits()
    {
        using var traced = new Traced();
        using var host = Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "one"), ada, Ct);

        var first = await CountAsync(dispatcher, acme, ada, traced);
        // Past the pipeline, so nothing moves a generation: what's kept is still answered.
        await postgres.ExecuteAsync($"select set_config('levee.platform', 'on', false); insert into notes values (gen_random_uuid(), '{acme}', 'raw', now())");
        var kept = await CountAsync(dispatcher, acme, ada, traced);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "two"), ada, Ct);
        var after = await CountAsync(dispatcher, acme, ada, traced);
        await host.StopAsync(Ct);

        Assert.Equal((1, "miss"), first);
        Assert.Equal((1, "hit"), kept);
        Assert.Equal((3, "miss"), after);
    }

    [Fact]
    public async Task A_write_moves_its_partitions_generation_as_it_commits_and_a_refused_one_moves_nothing()
    {
        using var host = Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (live, ada) = NewTenant("live");
        var partition = live.Split(':')[0];

        var before = await GenerationAsync(partition);
        var refused = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), live, "spam"), ada, Ct);
        var afterRefused = await GenerationAsync(partition);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), live, "fine"), ada, Ct);
        var afterWrite = await GenerationAsync(partition);
        await host.StopAsync(Ct);

        Assert.Equal("note.banned", refused.Error!.Code);
        Assert.Equal((0L, 0L, 1L), (before, afterRefused, afterWrite));
        Assert.Equal(0L, await GenerationAsync(live));
    }

    [Fact]
    public async Task A_write_in_one_mode_drops_another_modes_kept_read()
    {
        using var traced = new Traced();
        using var host = Build();
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (live, ada) = NewTenant("live");
        var test = WorkScope.Partitioned(live.Split(':')[0], "test");
        var tester = new Member(ada.Subject, test);

        await CountAsync(dispatcher, test, tester, traced);
        var kept = await CountAsync(dispatcher, test, tester, traced);
        await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), live, "live"), ada, Ct);
        var after = await CountAsync(dispatcher, test, tester, traced);
        await host.StopAsync(Ct);

        Assert.Equal((0, "hit"), kept);
        Assert.Equal((0, "miss"), after);
    }

    [Fact]
    public async Task The_generation_moves_only_with_the_writes_commit()
    {
        var (acme, _) = NewTenant();
        await using var writer = new NpgsqlConnection(postgres.App);
        await writer.OpenAsync(Ct);
        await using var write = await writer.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', $1, true)", writer, write))
        {
            scoped.Parameters.Add(new NpgsqlParameter { Value = acme });
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using (var audit = new NpgsqlCommand("select levee_audit_write(gen_random_uuid(), $1, 'ada', 'notes.create', '{}'::jsonb)", writer, write))
        {
            audit.Parameters.Add(new NpgsqlParameter { Value = acme });
            await audit.ExecuteNonQueryAsync(Ct);
        }

        var during = await ReadAsAppAsync(acme);
        await write.CommitAsync(Ct);
        var after = await ReadAsAppAsync(acme);

        Assert.Equal(("0:", "1:"), (during[..2], after[..2]));
    }

    private async Task<string> ReadAsAppAsync(string scope)
    {
        await using var reader = new NpgsqlConnection(postgres.App);
        await reader.OpenAsync(Ct);
        await using var read = await reader.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', $1, true)", reader, read))
        {
            scoped.Parameters.Add(new NpgsqlParameter { Value = scope });
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand("select levee_read_generations()", reader, read);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task The_runtime_role_reaches_its_own_generation_alone()
    {
        Assert.Equal("False", await postgres.TextAsync($"select has_table_privilege('app', '{LeveeSchema.ReadGenerationTable}', 'select')"));
        Assert.Equal("False", await postgres.TextAsync($"select has_table_privilege('app', '{LeveeSchema.ReadGenerationTable}', 'insert, update, delete, truncate')"));
        Assert.Equal("True", await postgres.TextAsync("select has_function_privilege('app', 'levee_read_generations()', 'execute')"));
        Assert.Equal("False", await postgres.TextAsync("select has_function_privilege('app', 'levee_read_generation_bump()', 'execute')"));
        Assert.Equal("False", await postgres.TextAsync("select has_function_privilege('jobs', 'levee_read_generations()', 'execute')"));
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var bump = new NpgsqlCommand($"update {LeveeSchema.ReadGenerationTable} set writes = 0", app);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => bump.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task A_platform_read_reads_no_generation()
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var read = await app.BeginTransactionAsync(Ct);
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", app, read))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand("select levee_read_generations()", app, read);

        Assert.IsType<DBNull>(await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task The_owners_work_across_scopes_drops_every_kept_read_as_it_commits()
    {
        var before = await GenerationAsync("");
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using (var rolledBack = await owner.BeginTransactionAsync(Ct))
        {
            await LeveeOwner.AcrossScopesAsync(rolledBack, Ct);
        }
        var afterRollback = await GenerationAsync("");
        await using (var committed = await owner.BeginTransactionAsync(Ct))
        {
            await LeveeOwner.AcrossScopesAsync(committed, Ct);
            await committed.CommitAsync(Ct);
        }

        Assert.Equal(before, afterRollback);
        Assert.Equal(before + 1, await GenerationAsync(""));
    }

    [Fact]
    public async Task A_write_waits_on_no_other_writes_generation()
    {
        var (acme, _) = NewTenant();
        await using var held = new NpgsqlConnection(postgres.App);
        await held.OpenAsync(Ct);
        await using var holding = await held.BeginTransactionAsync(Ct);
        await AuditAsync(held, holding, acme);

        // Another write in the partition commits while the first is still open, and the read counts it alone.
        await using var other = new NpgsqlConnection(postgres.App);
        await other.OpenAsync(Ct);
        await using (var committing = await other.BeginTransactionAsync(Ct))
        {
            await AuditAsync(other, committing, acme);
            await committing.CommitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        var between = await ReadAsAppAsync(acme);
        await holding.CommitAsync(Ct);

        Assert.Equal(("1:", "2:"), (between[..2], (await ReadAsAppAsync(acme))[..2]));
    }

    [Fact]
    public async Task A_billed_sends_record_and_its_outcome_count_in_no_generation()
    {
        var (acme, _) = NewTenant();
        var id = Guid.CreateVersion7();
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);

        async Task SendAsync(string sql)
        {
            await using var write = await app.BeginTransactionAsync(Ct);
            await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', $1, true)", app, write))
            {
                scoped.Parameters.Add(new NpgsqlParameter { Value = acme });
                await scoped.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, app, write);
            command.Parameters.Add(new NpgsqlParameter { Value = id });
            command.Parameters.Add(new NpgsqlParameter { Value = acme });
            await command.ExecuteNonQueryAsync(Ct);
            await write.CommitAsync(Ct);
        }

        await SendAsync("select levee_billed_send_begin($1, $2, 'ada', 'quotes.get', 'acme_quotes', 'quote', null)");
        var begun = await GenerationAsync(acme);
        await SendAsync("select levee_billed_send_end($1, 'answered', 200, null, true, 1) where $2 is not null");

        Assert.Equal((0L, 0L), (begun, await GenerationAsync(acme)));
        Assert.Equal("answered", await postgres.TextAsync("select outcome from levee_billed_send where id = $1", id));
    }

    [Fact]
    public async Task Folded_writes_count_as_many_as_were_made()
    {
        var (acme, _) = NewTenant();
        for (var i = 0; i < 120; i++)
        {
            await using var writer = new NpgsqlConnection(postgres.App);
            await writer.OpenAsync(Ct);
            await using var write = await writer.BeginTransactionAsync(Ct);
            await AuditAsync(writer, write, acme);
            await write.CommitAsync(Ct);
        }

        Assert.Equal(120L, await GenerationAsync(acme));
        Assert.True(await postgres.CountAsync($"select count(*) from {LeveeSchema.ReadGenerationTable} where partition = $1", acme) < 120);
    }

    private static async Task AuditAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string scope)
    {
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', $1, true)", connection, transaction))
        {
            scoped.Parameters.Add(new NpgsqlParameter { Value = scope });
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var audit = new NpgsqlCommand("select levee_audit_write(gen_random_uuid(), $1, 'ada', 'notes.create', '{}'::jsonb)", connection, transaction);
        audit.Parameters.Add(new NpgsqlParameter { Value = scope });
        await audit.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_cached_read_where_no_generation_is_kept_is_answered_and_never_kept()
    {
        var name = $"cached_{Guid.NewGuid():N}";
        var app = await postgres.DatabaseAsync(name);
        await using (var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString))
        {
            await owner.OpenAsync(Ct);
            await using var drop = new NpgsqlCommand("drop function levee_read_generations()", owner);
            await drop.ExecuteNonQueryAsync(Ct);
        }
        using var traced = new Traced();
        var logs = new Logs();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(logs);
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();

        var first = await CountAsync(dispatcher, acme, ada, traced);
        var again = await CountAsync(dispatcher, acme, ada, traced);

        Assert.Equal((0, "none"), first);
        Assert.Equal((0, "none"), again);
        Assert.Single(logs.Entries, e => e.Message.Contains("[Cached] reads aren't kept", StringComparison.Ordinal));
    }
}
