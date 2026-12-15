using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>
/// Two agents in one project, each its own holder, as the app's role: what's kept of a read, a key's answer, a job, a sealed
/// credential and the records of each call follow the holder as they follow the scope, so neither ever reaches the other's.
/// </summary>
public sealed partial class HolderPropagationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-held-ring-");

    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    private IHost Build(bool work = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<HeldMetersDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IHeldMeters, EfHeldMeters>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<HeldMetersDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
        {
            if (work)
            {
                o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
            }
        }).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddDataProtection().SetApplicationName("levee-held-tests").PersistKeysToFileSystem(_ring);
        builder.Services.AddLeveeProvider<MeteredApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private async Task<(IHost Host, Dispatcher Dispatcher, string Tenant, TenantAgent One, TenantAgent Two, ApiKey Manager)> StartAsync(bool work = false)
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{HeldMetersDb.Meters}'") == 0)
        {
            await postgres.ExecuteAsync(HeldMetersDb.Sql);
        }
        var host = Build(work);
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (host, host.Services.GetRequiredService<Dispatcher>(), tenant, new TenantAgent($"agent-1@{tenant}", tenant, "agent:1"),
            new TenantAgent($"agent-2@{tenant}", tenant, "agent:2"), new ApiKey($"key_{tenant}", tenant));
    }

    private static async Task<Guid> ConnectAsync(Dispatcher dispatcher, string tenant, Principal by, string name)
    {
        var id = Guid.CreateVersion7();
        Assert.True((await dispatcher.SendAsync(new HeldConnect(id, tenant, name, $"acct-{name}", $"key-{name}"), by, Ct)).IsSuccess);
        return id;
    }

    [Fact]
    public async Task A_kept_read_is_kept_for_each_holder_apart()
    {
        var (host, dispatcher, tenant, one, two, manager) = await StartAsync();
        using var _ = host;
        await ConnectAsync(dispatcher, tenant, one, "a1");
        await ConnectAsync(dispatcher, tenant, two, "a2");
        await ConnectAsync(dispatcher, tenant, manager, "p");
        var runs = Volatile.Read(ref HeldListHandler.Runs);

        Assert.Equal("a1,p", (await dispatcher.SendAsync(new HeldList(tenant), one, Ct)).Value);
        Assert.Equal("a2,p", (await dispatcher.SendAsync(new HeldList(tenant), two, Ct)).Value);
        Assert.Equal("p", (await dispatcher.SendAsync(new HeldList(tenant), manager, Ct)).Value);
        // Kept again, each its holder's: asked again, none runs.
        Assert.Equal("a1,p", (await dispatcher.SendAsync(new HeldList(tenant), one, Ct)).Value);
        Assert.Equal("a2,p", (await dispatcher.SendAsync(new HeldList(tenant), two, Ct)).Value);
        Assert.Equal(runs + 3, Volatile.Read(ref HeldListHandler.Runs));
    }

    [Fact]
    public async Task A_keys_answer_is_replayed_to_its_own_holder_alone()
    {
        var (host, dispatcher, tenant, one, _, _) = await StartAsync();
        using var running = host;
        // One subject sending as two holders, as the platform's work for two agents would: the key alone names neither.
        var first = (await dispatcher.SendAsync(new HeldEcho(tenant, "hello"), one, "same-key", Ct)).Value;
        var again = (await dispatcher.SendAsync(new HeldEcho(tenant, "hello"), one, "same-key", Ct)).Value;
        var sibling = (await dispatcher.SendAsync(new HeldEcho(tenant, "hello"), one with { Holder = "agent:2" }, "same-key", Ct)).Value;

        Assert.StartsWith("hello@agent:1#", first, StringComparison.Ordinal);
        Assert.Equal(first, again);
        Assert.StartsWith("hello@agent:2#", sibling, StringComparison.Ordinal);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from levee_idempotency where scope = $1 and key = 'same-key'", tenant));
    }

    [Fact]
    public async Task A_job_runs_holding_its_enqueuers_holder()
    {
        var (host, dispatcher, tenant, one, two, manager) = await StartAsync(work: true);
        using var _ = host;
        await ConnectAsync(dispatcher, tenant, one, "a1");
        await ConnectAsync(dispatcher, tenant, two, "a2");
        await ConnectAsync(dispatcher, tenant, manager, "p");
        await host.StartAsync(Ct);

        Assert.True((await dispatcher.SendAsync(new HeldEnqueue(tenant), one, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new HeldEnqueue(tenant), two, Ct)).IsSuccess);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync($"select count(*) from {HeldMetersDb.Marks} where tenant = $1 and seen like 'job:%'", tenant) < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "The held jobs never ran.");
            await Task.Delay(100, Ct);
        }
        await host.StopAsync(Ct);
        Assert.Equal("agent:1=job:a1,p;agent:2=job:a2,p", await postgres.TextAsync(
            $"select string_agg(holder || '=' || seen, ';' order by holder) from {HeldMetersDb.Marks} where tenant = $1 and seen like 'job:%'", tenant));
    }

    [Fact]
    public async Task A_holders_credential_opens_for_its_holder_and_a_sibling_never_loads_it()
    {
        var (host, dispatcher, tenant, one, two, _) = await StartAsync();
        using var __ = host;
        var a1 = await ConnectAsync(dispatcher, tenant, one, "a1");
        var a2 = await ConnectAsync(dispatcher, tenant, two, "a2");
        _wire.Answers("p-1", 1m).Answers("p-2", 2m);

        Assert.Equal(1m, (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", a1), one, Ct)).Value);
        Assert.Equal(2m, (await dispatcher.SendAsync(new HeldRead(tenant, "p-2", a2), two, Ct)).Value);
        Assert.Equal("probe.unseen", (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", a1), two, Ct)).Error!.Code);
        Assert.Equal([("acct-a1", "key-a1"), ("acct-a2", "key-a2")], _wire.Accounts.Select(a => (a.Account!, a.Key!)).ToArray());
        // The record of each send is its holder's: the sibling's reads of Levee's records show it none.
        Assert.Equal("agent:1,agent:2", await postgres.TextAsync(
            "select string_agg(holder, ',' order by holder) from levee_billed_send where scope = $1", tenant));
    }

    [Fact]
    public async Task A_key_issued_for_an_agent_opens_its_agents_credential_and_never_a_siblings()
    {
        var (host, dispatcher, tenant, one, two, _) = await StartAsync();
        using var __ = host;
        var a1 = await ConnectAsync(dispatcher, tenant, one, "a1");
        var a2 = await ConnectAsync(dispatcher, tenant, two, "a2");
        _wire.Answers("p-1", 1m);
        // As the Host makes it from a key issued for agent 1: the scope's client, holding that agent.
        var key = new Integration("abcdefghijkmnpqr", tenant, new HashSet<string> { "member" }, "agent:1");

        Assert.Equal(1m, (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", a1), key, Ct)).Value);
        Assert.Equal("probe.unseen", (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", a2), key, Ct)).Error!.Code);
        Assert.Equal([("acct-a1", "key-a1")], _wire.Accounts.Select(a => (a.Account!, a.Key!)).ToArray());
    }

    [Fact]
    public async Task Every_holders_operation_manages_a_credential_and_never_opens_one()
    {
        var (host, dispatcher, tenant, one, _, manager) = await StartAsync();
        using var __ = host;
        var a1 = await ConnectAsync(dispatcher, tenant, one, "a1");
        var p = await ConnectAsync(dispatcher, tenant, manager, "p");
        _wire.Answers("p-1", 3m);

        // Lists every agent's, and rotates the agent's key: sealed again under the agent's holder, which the agent then sends.
        Assert.Equal("a1,p", (await dispatcher.SendAsync(new HeldManage(tenant, a1, RotateTo: "rotated-key"), manager, Ct)).Value);
        Assert.Equal(3m, (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", a1), one, Ct)).Value);
        Assert.Equal(("rotated", "rotated-key"), _wire.Accounts.Single());

        // Never sends with one, the agent's or the project's own.
        Assert.Equal(LeveeErrors.Internal, (await dispatcher.SendAsync(new HeldManageSend(tenant, "p-1", a1), manager, Ct)).Error!.Code);
        Assert.Equal(LeveeErrors.Internal, (await dispatcher.SendAsync(new HeldManageSend(tenant, "p-1", p), manager, Ct)).Error!.Code);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("reaches every holder's rows (Holders = Holders.Any)", StringComparison.Ordinal) == true);
        Assert.Single(_wire.Accounts);
    }

    [Fact]
    public async Task A_projects_credential_taken_by_an_agent_is_that_agents_and_follows_no_one_after()
    {
        var (host, dispatcher, tenant, one, two, manager) = await StartAsync();
        using var _ = host;
        var p = await ConnectAsync(dispatcher, tenant, manager, "p");
        _wire.Answers("p-1", 1m);

        // Sealed holding none (as every credential before 0.17 was), then given to agent 1: sealed again under it, and it opens.
        Assert.True((await dispatcher.SendAsync(new HeldManage(tenant, p, GiveTo: "agent:1"), manager, Ct)).IsSuccess);
        Assert.Equal(1m, (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", p), one, Ct)).Value);

        // Moved to agent 2 by hand: what agent 1 held doesn't open for agent 2.
        await postgres.ExecuteAsync($"update {HeldMetersDb.Meters} set holder = 'agent:2' where id = '{p}'");
        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, (await dispatcher.SendAsync(new HeldRead(tenant, "p-1", p), two, Ct)).Error!.Code);
        Assert.Single(_wire.Accounts);
    }

    [Fact]
    public async Task A_held_calls_records_are_its_holders_to_read()
    {
        var (host, dispatcher, tenant, one, _, manager) = await StartAsync();
        using var running = host;
        var a1 = await ConnectAsync(dispatcher, tenant, one, "a1");
        await ConnectAsync(dispatcher, tenant, manager, "p");
        Assert.True((await dispatcher.SendAsync(new HeldManage(tenant, a1, RotateTo: "k"), manager, Ct)).IsSuccess);

        Assert.Equal("agent:1|f,none|f,none|t", await postgres.TextAsync(
            "select string_agg(coalesce(holder, 'none') || '|' || left(every_holder::text, 1), ',' order by coalesce(holder, 'none'), every_holder) from levee_audit where scope = $1",
            tenant));
        // As the app's role, each sees its own and the project's plain records, never a sibling's nor every holder's.
        Assert.Equal("probe.held_connect:agent:1,probe.held_connect:none", await AuditAsync(tenant, "agent:1"));
        Assert.Equal("probe.held_connect:none", await AuditAsync(tenant, "agent:2"));
        Assert.Equal("probe.held_connect:agent:1,probe.held_connect:none,probe.held_manage:none", await AuditAsync(tenant, "", any: true));
    }

    /// <summary>The audit as the app's role reads it, holding <paramref name="holder"/> (or every holder) in <paramref name="tenant"/>.</summary>
    private async Task<string> AuditAsync(string tenant, string holder, bool any = false)
    {
        await using var db = new NpgsqlConnection(postgres.App);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand(
            "select set_config('levee.scope', $1, true), set_config('levee.holder', $2, true), set_config('levee.holders', $3, true), set_config('levee.platform', 'off', true)",
            db, tx)
        {
            Parameters = { new() { Value = tenant }, new() { Value = holder }, new() { Value = any ? "any" : "" } },
        })
        {
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(
            "select string_agg(operation || ':' || coalesce(holder, 'none'), ',' order by operation, coalesce(holder, 'none')) from levee_audit", db, tx);
        return (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
    }
}
