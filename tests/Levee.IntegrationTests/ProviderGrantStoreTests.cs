using System.Net;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>A connection's consent handed in: what it carries is a credential, marked so no audit, outcome or schema holds it.</summary>
[Operation("probe.ledger_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ConnectLedger(string Tenant, string Connection, [property: Secret] string RefreshToken) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    // A record prints every member: [Secret] holds Levee's audit and outcomes, and this holds the record's own printing.
    public override string ToString() => $"ConnectLedger {{ Tenant = {Tenant}, Connection = {Connection} }}";
}

[Operation("probe.ledger_balance", "member")]
public sealed record ReadLedger(string Tenant, string Connection) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reads the ledger, writes a note, then refuses: the note goes, the grant the read refreshed stays.</summary>
[Operation("probe.ledger_then_refuse", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record ReadLedgerThenRefuse(string Tenant, string Connection, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectLedgerHandler(ProviderGrants<LedgerApi> grants) : IOperationHandler<ConnectLedger, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectLedger operation, OperationContext context, CancellationToken ct) =>
        grants.ConnectWithRefreshTokenAsync(operation.Connection, operation.RefreshToken, ct);
}

internal sealed class ReadLedgerHandler(LedgerApi ledger) : IOperationHandler<ReadLedger, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadLedger operation, OperationContext context, CancellationToken ct) =>
        (await ledger.BalanceAsync(operation.Connection, ct)).Map(b => b.Balance);
}

internal sealed class ReadLedgerThenRefuseHandler(LedgerApi ledger, INotes notes) : IOperationHandler<ReadLedgerThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReadLedgerThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        var balance = await ledger.BalanceAsync(operation.Connection, ct);
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From(balance.IsSuccess ? $"balance {balance.Value}" : "unread").Value, context.Now));
        return Error.Validation("probe.refused", "No.");
    }
}

/// <summary>Vendors' OAuth grants in Levee's schema, as the app's own role reaches them.</summary>
public sealed class ProviderGrantStoreTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly LedgerWire _wire = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    private IHost Build(string? app = null, Action<IServiceCollection>? more = null, Func<IServiceProvider, NpgsqlDataSource>? jobs = null,
        OAuthGrant grant = OAuthGrant.RefreshToken, Action<IServiceCollection>? database = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "list";
        if (database is null)
        {
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app ?? postgres.App));
        }
        else
        {
            database(builder.Services);
        }
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs ?? postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeOAuth(o =>
            {
                o.TokenEndpoint = new Uri("https://auth.ledger.test/oauth2/token");
                o.Grant = grant;
                o.ClientId = "ledger-client";
                o.ClientSecret = "client-secret-value";
            });
        builder.Services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        more?.Invoke(builder.Services);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task The_postgres_store_holds_what_every_store_holds()
    {
        using var host = Build();
        using var another = Build();

        await ProviderGrantStoreConformance.CheckAsync(host.Services.GetRequiredService<IProviderGrantStore>(), another.Services.GetRequiredService<IProviderGrantStore>(), Ct);
    }

    [Fact]
    public async Task The_runtime_role_reads_no_grant_but_through_its_writers()
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select count(*) from levee_provider_grant", app);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task A_tenants_connection_is_its_own_and_another_tenant_naming_it_has_no_grant()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (other, bob) = NewTenant();
        _wire.Token = body => Task.FromResult(LedgerWire.Issued(body.Contains("refresh-a", StringComparison.Ordinal) ? "token-a" : "token-other", 3600));

        var connected = await dispatcher.SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-a"), ada, Ct);
        var theirs = await dispatcher.SendAsync(new ReadLedger(other, "conn-1"), bob, Ct);
        var own = await dispatcher.SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);

        Assert.True(connected.IsSuccess);
        Assert.Equal(LeveeErrors.ProviderNotConnected, theirs.Error?.Code);
        Assert.Equal(5m, own.Value);
        Assert.Equal(["Bearer token-a"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_provider_grant where scope = $1 and grant_value is not null", tenant));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_provider_grant where scope = $1 and grant_value is not null", other));
    }

    [Fact]
    public async Task A_refreshed_grant_stays_kept_when_its_operation_rolls_back()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-rotated"));
        await dispatcher.SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-0"), ada, Ct);

        var refused = await dispatcher.SendAsync(new ReadLedgerThenRefuse(tenant, "conn-1", note), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal(1, await postgres.CountAsync(
            "select count(*) from levee_provider_grant where scope = $1 and position(convert_to('refresh-rotated', 'utf8') in grant_value) > 0", tenant));
    }

    [Fact]
    public async Task A_host_that_refreshes_grants_doesnt_start_on_a_store_that_isnt_durable()
    {
        using var memory = Build(more: s => s.AddLeveeProviderGrantsInMemory());
        using var durable = Build();

        var refused = await Record.ExceptionAsync(() => memory.StartAsync(Ct));
        await durable.StartAsync(Ct);
        await durable.StopAsync(Ct);

        Assert.Contains("ledger authenticates by each connection's OAuth grant, and the grant store, ProviderGrantsInMemory, isn't durable", refused?.Message ?? "",
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_refreshes_grants_doesnt_start_with_no_store_and_one_on_its_clients_own_grant_needs_none_durable()
    {
        using var unkept = Build(more: s => s.RemoveAll<IProviderGrantStore>());
        using var clients = Build(grant: OAuthGrant.ClientCredentials, more: s => s.AddLeveeProviderGrantsInMemory());

        var refused = await Record.ExceptionAsync(() => unkept.StartAsync(Ct));
        await clients.StartAsync(Ct);
        await clients.StopAsync(Ct);

        Assert.Contains("ledger authenticates by each connection's OAuth grant, and no IProviderGrantStore is registered to keep them", refused?.Message ?? "",
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A select, and a privilege the check doesn't name: Postgres 17's maintain (16's trigger where it has none), read from the
    /// table's ACL as any other.
    /// </summary>
    [Theory]
    [InlineData("grant select on public.levee_provider_grant to app")]
    [InlineData("do $$ begin if current_setting('server_version_num')::int >= 170000 then execute 'grant maintain on public.levee_provider_grant to app'; else execute 'grant trigger on public.levee_provider_grant to app'; end if; end $$")]
    [InlineData("grant update (version) on public.levee_provider_grant to app")]
    public async Task A_host_doesnt_start_where_the_runtime_role_reaches_the_grants_table_itself(string grant)
    {
        await postgres.ExecuteAsync(grant);
        using var readable = Build();
        var refused = await Record.ExceptionAsync(() => readable.StartAsync(Ct));
        await postgres.ExecuteAsync(PostgresFixture.Grants);
        using var granted = Build();
        await granted.StartAsync(Ct);
        await granted.StopAsync(Ct);

        Assert.Contains("ledger authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.levee_provider_grant itself",
            refused?.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// An initializer of the app's sets the search path on each of its connections, which a connection made from its string
    /// lacks: the grant's connection would resolve another target than the operations' passed, so nothing is kept there.
    /// </summary>
    [Fact]
    public async Task A_grant_that_would_be_kept_where_no_check_looked_is_refused()
    {
        using var host = Build(database: services =>
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(postgres.App)
                .UsePhysicalConnectionInitializer(c => Initialize(c).GetAwaiter().GetResult(), Initialize).Build());
            services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        });
        var (tenant, ada) = NewTenant();

        var connected = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-0"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, connected.Error?.Code);
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains("A vendor's OAuth grant would be kept somewhere else", StringComparison.Ordinal) == true);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_provider_grant where scope = $1", tenant));

        static async Task Initialize(NpgsqlConnection connection)
        {
            await using var path = new NpgsqlCommand("set search_path = public", connection);
            await path.ExecuteNonQueryAsync();
        }
    }

    /// <summary>A predefined role reaches every table with no entry in its ACL.</summary>
    [Fact]
    public async Task A_host_doesnt_start_where_the_runtime_role_belongs_to_a_role_that_reads_every_table()
    {
        await postgres.ExecuteAsync("grant pg_read_all_data to app");
        Exception? refused;
        try
        {
            using var reading = Build();
            refused = await Record.ExceptionAsync(() => reading.StartAsync(Ct));
        }
        finally
        {
            await postgres.ExecuteAsync("revoke pg_read_all_data from app");
        }

        Assert.Contains("ledger authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.levee_provider_grant itself",
            refused?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_consents_refresh_token_is_in_no_audit_or_log()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600));

        var connected = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-secret-value"), ada, Ct);
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);

        Assert.True(connected.IsSuccess);
        Assert.Contains("conn-1", await postgres.TextAsync("select input::text from levee_audit where scope = $1 and operation = 'probe.ledger_connect'", tenant),
            StringComparison.Ordinal);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and input::text like '%refresh-secret-value%'", tenant));
        Assert.Single(_wire.Exchanges);
        Assert.DoesNotContain(_logs.Entries, e => $"{e.Message} {e.Exception}".Contains("refresh-secret-value", StringComparison.Ordinal));
        Assert.DoesNotContain("refresh-secret-value", new ConnectLedger(tenant, "conn-1", "refresh-secret-value").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_refreshes_grants_doesnt_start_on_an_alpha6_installation_until_its_upgraded_then_keeps_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(container.GetConnectionString());
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.6");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), ct));
        await AsOwner(SampleDbContext.Sql);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), ct));
        var app = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "jobs", Password = "jobs" }.ConnectionString;
        const string refusal = "ledger authenticates by each connection's OAuth grant, kept in public.levee_provider_grant, and public's Levee schema has no levee_provider_grant or its writers (an installation from before 0.0.1-alpha.6.1)";
        var ada = new Member("ada@acme", "acme");
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));

        using (var starting = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs)))
        {
            var refused = await Record.ExceptionAsync(() => starting.StartAsync(ct));
            Assert.Contains(refusal, refused?.ToString() ?? "", StringComparison.Ordinal);
        }
        await AsOwner(LeveeSchema.Upgrade());
        await AsOwner(PostgresFixture.Grants);
        using var host = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs));
        await host.StartAsync(ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var connected = await dispatcher.SendAsync(new ConnectLedger("acme", "conn-1", "refresh-0"), ada, ct);
        var balance = await dispatcher.SendAsync(new ReadLedger("acme", "conn-1"), ada, ct);
        await host.StopAsync(ct);

        Assert.True(connected.IsSuccess);
        Assert.Equal(5m, balance.Value);
    }
}
