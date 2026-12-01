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
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

[Operation("probe.ledger_connect", "member")]
public sealed record ConnectLedger(string Tenant, string Connection, string RefreshToken) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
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

    public void Dispose() => _wire.Dispose();

    private IHost Build(string? app = null, Action<IServiceCollection>? more = null, Func<IServiceProvider, NpgsqlDataSource>? jobs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app ?? postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(jobs ?? postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeOAuth(o =>
            {
                o.TokenEndpoint = new Uri("https://auth.ledger.test/oauth2/token");
                o.Grant = OAuthGrant.RefreshToken;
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

        await ProviderGrantStoreConformance.CheckAsync(host.Services.GetRequiredService<IProviderGrantStore>(), Ct);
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
    public async Task A_host_doesnt_start_where_the_runtime_role_reaches_the_grants_table_itself()
    {
        await postgres.ExecuteAsync("grant select on public.levee_provider_grant to app");
        using var readable = Build();
        var refused = await Record.ExceptionAsync(() => readable.StartAsync(Ct));
        await postgres.ExecuteAsync(PostgresFixture.Grants);
        using var granted = Build();
        await granted.StartAsync(Ct);
        await granted.StopAsync(Ct);

        Assert.Contains("ledger authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.levee_provider_grant itself",
            refused?.Message ?? "", StringComparison.Ordinal);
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
