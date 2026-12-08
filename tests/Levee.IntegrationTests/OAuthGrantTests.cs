using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Connections' OAuth grants as the app's own role keeps them: every guarantee of the grant ledger checked on Postgres across
/// two hosts and on the in-memory ledger, the tables reachable through Levee's writers alone, a disconnect in its operation's
/// transaction and everything else beside it, and a Host that doesn't start without what keeps them.
/// </summary>
public sealed class OAuthGrantTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _ring = Directory.CreateTempSubdirectory("levee-ring-").FullName;

    public void Dispose() => Directory.Delete(_ring, recursive: true);

    /// <param name="ring">How the host's Data Protection is composed; by default the ring every node shares, under the app's name.</param>
    private IHost Build(Action<IServiceCollection>? ring = null, string? contentRoot = null, string environment = "Production", bool uses = true)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = contentRoot ?? Directory.CreateTempSubdirectory("levee-host-").FullName,
        });
        // Production's builder, which doesn't validate every handler the fixtures register; only the environment the checks read differs.
        builder.Services.AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = environment, ContentRootPath = builder.Environment.ContentRootPath, ApplicationName = builder.Environment.ApplicationName,
        });
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        (ring ?? (s => s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring))))(builder.Services);
        if (uses)
        {
            builder.Services.AddSingleton(new OAuthGrantUse("acme_files"));
        }
        return builder.Build();
    }

    private static OAuthGrantKey NewKey() => OAuthGrantKey.Of("acme_files", new OAuthConnectionRow("levee", "public", "connections", Guid.CreateVersion7(), Guid.CreateVersion7()));

    private static WorkScope NewTenant() => new($"t{Guid.CreateVersion7():N}", ReadOnly: false);

    private static OAuthIssued Issued(string name, TimeSpan? lifetime = null) =>
        new(new OAuthToken($"access-{name}"), lifetime ?? TimeSpan.FromHours(1), new OAuthToken($"refresh-{name}"), TimeProvider.System.GetTimestamp());

    private static async Task<IReadOnlyList<string>> ProblemsAsync(IHost host, IStartCheck check)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await check.ProblemsAsync(scope.ServiceProvider, Ct);
    }

    private static async Task<OAuthGrantRead> ConnectAsync(ComposedNode node, OAuthGrants grants, WorkScope tenant, OAuthGrantKey key, string name)
    {
        var turn = await node.InAsync(tenant, call => grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct), Ct);
        Assert.True(await node.InAsync(tenant, call => grants.EndConsentAsync(key, turn!.Value, Issued(name), call), Ct));
        return await node.InAsync(tenant, call => grants.ReadAsync(key, call, Ct), Ct);
    }

    [Fact]
    public async Task Postgres_holds_every_guarantee_across_two_hosts_with_their_own_directories_and_one_ring()
    {
        using var one = Build();
        using var two = Build();

        await OAuthGrantConformance.CheckAsync(new ComposedNode(one.Services), new ComposedNode(two.Services), Ct);

        // A third, built after: a restart reads what the first two kept.
        using var restarted = Build();
        var (node, grants) = (new ComposedNode(one.Services), one.Services.GetRequiredService<OAuthGrants>());
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(node, grants, tenant, key, "restart");
        var read = await new ComposedNode(restarted.Services).InAsync(tenant, call => restarted.Services.GetRequiredService<OAuthGrants>().ReadAsync(key, call, Ct), Ct);
        Assert.Equal("access-restart", read.Access?.Value);
    }

    [Fact]
    public async Task The_in_memory_ledger_holds_every_guarantee_it_shares_with_postgres()
    {
        using var host = Build();
        var ledger = new OAuthGrantsInMemory(TimeProvider.System);
        var seal = host.Services.GetRequiredService<IOAuthGrantSeal>();

        await OAuthGrantConformance.CheckAsync(new LedgerNode(ledger, seal), new LedgerNode(ledger, seal), Ct);
    }

    [Fact]
    public async Task The_runtime_role_reaches_neither_table_and_a_writer_holds_to_its_transactions_scope()
    {
        using var host = Build();
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(new ComposedNode(host.Services), host.Services.GetRequiredService<OAuthGrants>(), tenant, key, "role");
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);

        async Task<string> RefusedAsync(string sql, string scope = "", string platform = "off")
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, tx)
            {
                Parameters = { new() { Value = scope }, new() { Value = platform } },
            })
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, app, tx);
            return (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct))).SqlState;
        }

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await RefusedAsync("select * from levee_oauth_grant"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await RefusedAsync("select * from levee_oauth_code"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await RefusedAsync("update levee_oauth_grant set state = 'connected'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await RefusedAsync("delete from levee_oauth_code"));
        // Named for the tenant from another tenant's transaction, or from the platform's.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            await RefusedAsync($"select * from levee_oauth_grant_read('{tenant.Key}', 'acme_files', '{key.Connection}')", scope: "another"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            await RefusedAsync($"select * from levee_oauth_grant_read('{tenant.Key}', 'acme_files', '{key.Connection}')", scope: tenant.Key!, platform: "on"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await RefusedAsync("select levee_oauth_grant_scope('')"));
    }

    [Fact]
    public async Task Tokens_reach_the_table_sealed_and_a_refresh_token_never_leaves_through_a_read()
    {
        using var host = Build();
        var (tenant, key) = (NewTenant(), NewKey());
        await ConnectAsync(new ComposedNode(host.Services), host.Services.GetRequiredService<OAuthGrants>(), tenant, key, "sealed-at-rest");

        Assert.Equal(1, await postgres.CountAsync("""
            select count(*) from levee_oauth_grant where connection = $1 and access_token is not null and refresh_token is not null
              and position(convert_to('access-sealed-at-rest', 'UTF8') in access_token) = 0 and position(convert_to('refresh-sealed-at-rest', 'UTF8') in refresh_token) = 0
            """, key.Connection));
        Assert.Equal("generation,issuance,state,access_token,access_for,refreshable", await postgres.TextAsync("""
            select string_agg(p, ',' order by o) from unnest((select proargnames from pg_proc where oid = 'public.levee_oauth_grant_read(text, text, text)'::regprocedure)) with ordinality a(p, o)
            where o > 3
            """));
    }

    [Fact]
    public async Task A_disconnect_commits_and_rolls_back_with_its_operation_and_what_was_kept_beside_it_stays()
    {
        using var host = Build();
        var node = new ComposedNode(host.Services);
        var grants = host.Services.GetRequiredService<OAuthGrants>();
        var (tenant, key) = (NewTenant(), NewKey());
        var read = await ConnectAsync(node, grants, tenant, key, "d0");

        // Claimed beside, then disconnected in the same unit, which rolls back: the claim stays committed, and its end there is refused
        // without waiting on the unit's own lock on the row.
        var claim = await node.InAsync(tenant, async call =>
        {
            var claimed = Assert.IsType<OAuthRefresh.Claimed>(await grants.BeginRefreshAsync(read, TimeSpan.FromMilliseconds(500), call, Ct)).Claim;
            await grants.DisconnectAsync(key, call, Ct);
            Assert.Equal(OAuthGrantState.None, (await grants.ReadAsync(key, call, Ct)).State);
            Assert.Equal(OAuthRefreshEnd.Changed, await grants.EndRefreshAsync(claimed, OAuthRefreshOutcome.Refreshed, Issued("d1"), call).WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.IsType<OAuthRefresh.Changed>(await grants.BeginRefreshAsync(read, TimeSpan.FromSeconds(30), call, Ct));
            Assert.StartsWith("oauth.conformance took a consent for acme_files's OAuth grant for a connection after disconnecting it in the same operation",
                Assert.Throws<InvalidOperationException>(() => grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct).GetAwaiter().GetResult()).Message,
                StringComparison.Ordinal);
            return claimed;
        }, Ct, rollBack: true);
        Assert.NotNull(claim);
        Assert.Equal(OAuthGrantState.Refreshing, (await node.InAsync(tenant, call => grants.ReadAsync(key, call, Ct), Ct)).State);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        // Its refresh token reached the wire, as far as anyone knows: spent, never handed out again.
        Assert.Equal(OAuthGrantState.Spent, (await node.InAsync(tenant, call => grants.ReadAsync(key, call, Ct), Ct)).State);

        // A code recorded in a unit that rolls back stays recorded.
        var code = $"code-{Guid.CreateVersion7():N}";
        Assert.NotNull(await node.InAsync(tenant, call => grants.BeginConsentAsync(key, code, call, Ct), Ct, rollBack: true));
        Assert.Null(await node.InAsync(tenant, call => grants.BeginConsentAsync(key, code, call, Ct), Ct));

        // Committed, a disconnect holds on another host's next read.
        var other = NewKey();
        await ConnectAsync(node, grants, tenant, other, "d2");
        await node.InAsync(tenant, async call => { await grants.DisconnectAsync(other, call, Ct); return 0; }, Ct);
        using var another = Build();
        Assert.Equal(OAuthGrantState.None,
            (await new ComposedNode(another.Services).InAsync(tenant, call => another.Services.GetRequiredService<OAuthGrants>().ReadAsync(other, call, Ct), Ct)).State);
    }

    [Fact]
    public async Task An_access_token_ends_from_its_writes_arrival_however_long_it_waits_on_the_row()
    {
        using var host = Build();
        var node = new ComposedNode(host.Services);
        var grants = host.Services.GetRequiredService<OAuthGrants>();
        var (tenant, key) = (NewTenant(), NewKey());
        var turn = await node.InAsync(tenant, call => grants.BeginConsentAsync(key, $"code-{Guid.CreateVersion7():N}", call, Ct), Ct);

        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var holding = await owner.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("select 1 from levee_oauth_grant where connection = $1 for update", owner, holding) { Parameters = { new() { Value = key.Connection } } })
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }
        var ending = node.InAsync(tenant, call => grants.EndConsentAsync(key, turn!.Value, Issued("waited", TimeSpan.FromSeconds(1)), call), Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        await holding.CommitAsync(Ct);
        Assert.True(await ending);

        var read = await node.InAsync(tenant, call => grants.ReadAsync(key, call, Ct), Ct);
        Assert.Equal("access-waited", read.Access?.Value);
        Assert.False(read.Usable(TimeProvider.System, TimeSpan.Zero));
    }

    [Fact]
    public async Task An_ordinary_owner_installs_the_writers_and_its_runtime_role_keeps_a_grant_through_them()
    {
        await postgres.ExecuteAsync("""
            create role oauth_owner login password 'oauth' nosuperuser nobypassrls;
            create role oauth_app login password 'oauth' nosuperuser nobypassrls;
            create schema oauth authorization oauth_owner;
            """);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "oauth_owner", Password = "oauth" }.ConnectionString;
        await OwnerSetup.ExecuteAsync(owner, LeveeSchema.Create("oauth") + LeveeSchema.Grants("oauth_app", "oauth"), Ct);
        await using var app = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "oauth_app", Password = "oauth", SearchPath = "oauth" }.ConnectionString);
        await app.OpenAsync(Ct);

        async Task<object?> AsAppAsync(string sql)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", app, tx))
            {
                await set.ExecuteNonQueryAsync(Ct);
            }
            await using var command = new NpgsqlCommand(sql, app, tx);
            var answer = await command.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return answer;
        }

        var turn = (long)(await AsAppAsync("select oauth.levee_oauth_consent_begin('acme', 'acme_files', 'c1', sha256('code'::bytea))"))!;
        Assert.Equal(true, await AsAppAsync($"select oauth.levee_oauth_consent_end('acme', 'acme_files', 'c1', {turn}, '\\x01', interval '1 hour', '\\x02')"));
        Assert.Equal("connected", await AsAppAsync("select state from oauth.levee_oauth_grant_read('acme', 'acme_files', 'c1')"));
        Assert.Equal("claimed", await AsAppAsync($"select found from oauth.levee_oauth_refresh_begin('acme', 'acme_files', 'c1', {turn}, 1, interval '1 minute', false)"));
        Assert.Equal(DBNull.Value, await AsAppAsync("select oauth.levee_oauth_consent_begin('acme', 'acme_files', 'c2', sha256('code'::bytea))"));
    }

    [Fact]
    public async Task Before_its_upgrade_a_Host_keeping_grants_doesnt_start_and_after_it_does()
    {
        using var host = Build();
        await postgres.ExecuteAsync("drop function levee_oauth_refresh_end(text, text, text, uuid, bigint, text, bytea, interval, bytea)");
        try
        {
            Assert.Contains(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()),
                p => p.Contains("acme_files authenticates by each connection's OAuth grant, and public's Levee schema has no levee_oauth_grant", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(LeveeSchema.Upgrade() + PostgresFixture.Grants);
        }
        Assert.DoesNotContain(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));

        // A Host with no provider keeping grants isn't refused for them. Each asked fresh: a Host that passed once isn't asked again.
        using var none = Build(uses: false);
        using var ungranted = Build();
        await postgres.ExecuteAsync("revoke execute on function levee_oauth_grant_read(text, text, text) from app");
        try
        {
            Assert.DoesNotContain(await ProblemsAsync(none, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));
            Assert.Contains(await ProblemsAsync(ungranted, new IsolationAtStart<SampleDbContext>()),
                p => p.Contains("the runtime role isn't granted their writers", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
    }

    [Fact]
    public async Task A_runtime_role_that_could_read_a_grant_past_the_writers_doesnt_start_until_its_grants_run_again()
    {
        using var host = Build();
        await postgres.ExecuteAsync("grant select (connection) on levee_oauth_grant to app");
        try
        {
            Assert.Contains(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()),
                p => p.Contains("acme_files authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.levee_oauth_grant itself", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(PostgresFixture.Grants);
        }
        Assert.DoesNotContain(await ProblemsAsync(host, new IsolationAtStart<SampleDbContext>()), p => p.Contains("OAuth grant", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Outside_Development_a_ring_each_node_keeps_for_itself_or_names_by_its_directory_is_refused()
    {
        using var defaults = Build(s => s.AddDataProtection());
        using var unnamed = Build(s => s.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(_ring)));
        using var ephemeral = Build(s => s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring))
            .Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider()));
        using var none = Build(_ => { });
        using var held = Build();
        using var development = Build(s => s.AddDataProtection(), environment: "Development");

        var refused = await ProblemsAsync(defaults, OAuthKeyRingAtStart.Instance);
        Assert.Contains(refused, p => p.StartsWith("acme_files authenticates by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no repository keeps the ring", StringComparison.Ordinal));
        Assert.Contains(refused, p => p.Contains("no application name is set", StringComparison.Ordinal));
        Assert.Equal(["no application name is set"], [.. (await ProblemsAsync(unnamed, OAuthKeyRingAtStart.Instance)).Select(p => p.Contains("no application name is set", StringComparison.Ordinal) ? "no application name is set" : p)]);
        Assert.Contains(await ProblemsAsync(ephemeral, OAuthKeyRingAtStart.Instance), p => p.Contains("EphemeralDataProtectionProvider, that doesn't use the key ring", StringComparison.Ordinal));
        Assert.Contains(await ProblemsAsync(none, OAuthKeyRingAtStart.Instance), p => p.Contains("and none is registered", StringComparison.Ordinal));
        Assert.Empty(await ProblemsAsync(held, OAuthKeyRingAtStart.Instance));
        Assert.Empty(await ProblemsAsync(development, OAuthKeyRingAtStart.Instance));
    }

    [Fact]
    public async Task A_Host_keeping_grants_in_memory_or_nowhere_doesnt_start()
    {
        using var held = Build();
        using var memory = Build(s =>
        {
            s.AddDataProtection().SetApplicationName("levee-oauth-tests").PersistKeysToFileSystem(new DirectoryInfo(_ring));
            s.AddSingleton<IOAuthGrantLedger>(new OAuthGrantsInMemory(TimeProvider.System));
        });
        var bare = new ServiceCollection();
        bare.AddSingleton(new OAuthGrantUse("acme_files"));
        await using var nowhere = bare.BuildServiceProvider();

        Assert.Empty(await ProblemsAsync(held, OAuthGrantStoreAtStart.Instance));
        Assert.Equal(["acme_files authenticates by each connection's OAuth grant, kept here in a store that a restart loses (one in memory, a test's), and a rotated "
            + "refresh token lost is a grant lost. Fix: compose the app's database with AddLeveePostgres<<YourDbContext>>(); keep the in-memory store to tests."],
            await ProblemsAsync(memory, OAuthGrantStoreAtStart.Instance));
        Assert.StartsWith("acme_files authenticates by each connection's OAuth grant, and no store of Levee's keeps grants between nodes here.",
            Assert.Single(await OAuthGrantStoreAtStart.Instance.ProblemsAsync(nowhere, Ct)), StringComparison.Ordinal);
        // As the Host starts, not just when asked.
        var start = await Assert.ThrowsAsync<InvalidOperationException>(() => memory.StartAsync(Ct));
        Assert.Contains("kept here in a store that a restart loses", start.Message, StringComparison.Ordinal);
    }
}
