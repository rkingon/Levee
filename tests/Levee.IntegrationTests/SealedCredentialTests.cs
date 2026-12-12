using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>A tenant's vendor credential, sealed on its own connection's row and sent as that connection, as the app's own role.</summary>
public sealed partial class SealedCredentialTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    private readonly LedgerWire _ledger = new();

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");

    private readonly Logs _logs = new();

    private CountingRing? _keys;

    private readonly OpeningsHeard _heard = new();

    public void Dispose()
    {
        _wire.Dispose();
        _ledger.Dispose();
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    /// <param name="app">The database the app's context connects to; the fixture's unset.</param>
    /// <param name="elsewhere">Where its context connects instead, chosen per call, while <see cref="ConnectionRoute.Elsewhere"/> is set.</param>
    private IHost Build(bool keyRing = true, string application = "levee-sealed-tests", string tokenUrl = "https://auth.ledger.test/oauth2/token",
        string? meterMovedTo = null, Action<IServiceCollection>? more = null, string? app = null, string? elsewhere = null, Action<LeveeOptions>? levee = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app ?? postgres.App));
        if (elsewhere is null)
        {
            builder.Services.AddDbContext<MeterConnectionsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        }
        else
        {
            builder.Services.AddKeyedSingleton(nameof(elsewhere), (_, _) => NpgsqlDataSource.Create(elsewhere));
            builder.Services.AddDbContext<MeterConnectionsDb>((sp, o) => o.UseNpgsql(ConnectionRoute.Elsewhere
                ? sp.GetRequiredKeyedService<NpgsqlDataSource>(nameof(elsewhere)) : sp.GetRequiredService<NpgsqlDataSource>()));
        }
        builder.Services.AddScoped<IConnections, EfConnections>();
        builder.Services.AddLeveeOperations(builder.Configuration, levee);
        builder.Services.AddLeveePostgres<MeterConnectionsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (keyRing)
        {
            builder.Services.AddDataProtection().SetApplicationName(application).PersistKeysToFileSystem(_ring);
            // Registered last, so it's the ring Levee is handed: the same keys, behind a store a test can take down.
            _keys = new CountingRing(DataProtectionProvider.Create(_ring, ring => ring.SetApplicationName(application)));
            builder.Services.AddSingleton<IDataProtectionProvider>(_keys);
        }
        builder.Services.AddSingleton<ICredentialOpenings>(_heard);
        more?.Invoke(builder.Services);
        builder.Services.AddLeveeProvider<MeteredApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        if (meterMovedTo is not null)
        {
            builder.Services.AddHttpClient($"Levee.Http:{typeof(MeteredApi).FullName}").ConfigureHttpClient(http => http.BaseAddress = new Uri(meterMovedTo));
        }
        builder.Services.AddSingleton(new TenantLedgerSettings(new Uri(tokenUrl)));
        builder.Services.AddLeveeProvider<TenantLedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeConnectionClientCredentials<TenantLedgerSettings, LedgerClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret, o => o.Connections = 2);
        // The ledger and its token endpoint; the meter's own handler, set on its client, is configured after the defaults.
        builder.Services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _ledger));
        return builder.Build();
    }

    /// <summary>The connections table, once per database: every test in a class shares its fixture's.</summary>
    private async Task TableAsync()
    {
        if (await postgres.CountAsync($"select count(*) from pg_class where relname = '{MeterConnectionsDb.Table}'") == 0)
        {
            await postgres.ExecuteAsync(MeterConnectionsDb.Sql);
        }
    }

    // Unstarted, as other models of the tests' own are: the probes' catalog names roots of the sample's model.
    private async Task<(IHost Host, Dispatcher Dispatcher, string Tenant, Member Member)> StartAsync()
    {
        await TableAsync();
        var host = Build();
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (host, host.Services.GetRequiredService<Dispatcher>(), tenant, new Member($"ada@{tenant}", tenant));
    }

    /// <summary>Why a call answered internal: the bug Levee threw, as it's logged.</summary>
    private void Refused(string because) =>
        Assert.Contains(_logs.Entries, e => e.Exception?.Message.Contains(because, StringComparison.Ordinal) == true);

    private CountingRing Keys => _keys!;

    private Task<long> SendsAsync(string tenant) => postgres.CountAsync("select count(*) from levee_billed_send where scope = $1", tenant);

    [Fact]
    public async Task A_credential_is_sealed_on_its_row_and_sent_as_its_connection()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 2.5m);

        var connected = await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-1", "key-of-acct-1"), ada, Ct);
        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        Assert.True(connected.IsSuccess);
        Assert.Equal(2.5m, read.Value);
        Assert.Equal(("acct-1", "key-of-acct-1"), Assert.Single(_wire.Accounts));
        Assert.Equal($"public.{MeterConnectionsDb.Table}/{id:D}", await postgres.TextAsync("select connection from levee_billed_send where scope = $1", tenant));
        Assert.Equal(0, await postgres.CountAsync(
            $"select count(*) from {MeterConnectionsDb.Table} where id = $1 and (position('key-of-acct-1'::bytea in key) > 0 or position('acct-1'::bytea in key) > 0)", id));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and input::text like '%key-of-acct-1%'", tenant));
    }

    [Fact]
    public async Task A_credential_loaded_untracked_is_sent_and_a_column_read_alone_is_refused_before_anything_is_recorded()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-2", "key-2"), ada, Ct);

        var untracked = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, MeterLoad.Untracked), ada, Ct);
        var column = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-2", id, MeterLoad.Column), ada, Ct);

        Assert.Equal(1m, untracked.Value);
        Assert.Equal(LeveeErrors.Internal, column.Error?.Code);
        Refused("read from no row (a query that selected the column alone)");
        Assert.Single(_wire.Accounts);
        Assert.Equal(1, await SendsAsync(tenant));
    }

    [Fact]
    public async Task A_credential_sealed_in_an_operation_isnt_sent_in_it_however_its_had_again_and_nothing_commits()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();

        var read = await dispatcher.SendAsync(new ConnectMeterAndRead(id, tenant, "p-1", "key-3"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Refused("in the operation that sealed it, which may still roll back");
        Assert.Empty(_wire.Accounts);
        Assert.Equal(0, await SendsAsync(tenant));
        Assert.Equal(0, await postgres.CountAsync($"select count(*) from {MeterConnectionsDb.Table} where id = $1", id));
    }

    [Fact]
    public async Task A_credential_kept_past_the_operation_that_loaded_it_isnt_sent_from_another()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-4", "key-4"), ada, Ct);
        await dispatcher.SendAsync(new KeepMeterKey(tenant, id), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterKept(tenant, "p-1"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Refused("outside the operation that loaded it"); 
        Assert.Empty(_wire.Accounts);
        Assert.Equal(0, await SendsAsync(tenant));
    }

    [Fact]
    public async Task Ciphertext_copied_into_another_row_doesnt_open_and_nothing_is_sent()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (from, to) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectMeter(from, tenant, "acct-5", "key-5"), ada, Ct);
        await dispatcher.SendAsync(new ConnectMeter(to, tenant, "acct-6", "key-6"), ada, Ct);
        await postgres.ExecuteAsync($"update {MeterConnectionsDb.Table} t set key = f.key from {MeterConnectionsDb.Table} f where f.id = '{from}' and t.id = '{to}'");

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", to), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, read.Error?.Code);
        Assert.Equal(ErrorKind.Forbidden, read.Error!.Kind);
        Assert.False(read.Error.Transient);
        Assert.Empty(_wire.Accounts);
        Assert.Equal(0, await SendsAsync(tenant));
    }

    [Fact]
    public async Task A_credential_set_from_another_row_is_refused_as_it_saves()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (from, to) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await dispatcher.SendAsync(new ConnectMeter(from, tenant, "acct-7", "key-7"), ada, Ct);
        await dispatcher.SendAsync(new ConnectMeter(to, tenant, "acct-8", "key-8"), ada, Ct);
        var before = await postgres.TextAsync($"select encode(key, 'hex') from {MeterConnectionsDb.Table} where id = $1", to);

        var moved = await dispatcher.SendAsync(new MoveMeterKey(tenant, from, to), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, moved.Error?.Code);
        Refused("loaded from another row or column"); 
        Assert.Equal(before, await postgres.TextAsync($"select encode(key, 'hex') from {MeterConnectionsDb.Table} where id = $1", to));
    }

    [Fact]
    public async Task A_rotated_credential_is_sealed_again_and_sent_as_its_new_key()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m).Answers("p-2", 2m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-9", "old-key"), ada, Ct);
        await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-9", "new-key"), ada, Ct);
        await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-2", id), ada, Ct);

        Assert.Equal(["old-key", "new-key"], _wire.Accounts.Select(a => a.Key));
    }

    [Fact]
    public async Task A_member_the_send_needs_and_the_credential_doesnt_have_is_refused_and_a_null_member_it_doesnt_need_round_trips()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 1m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-10", "key-10", Region: null), ada, Ct);

        var region = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id, Member: "Region"), ada, Ct);
        var key = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, region.Error?.Code);
        Assert.Contains("has no Region, which the send puts on the wire", region.Error!.Message, StringComparison.Ordinal);
        Assert.Equal(1m, key.Value);
    }

    [Fact]
    public async Task A_credential_sealed_by_one_process_opens_in_the_next_sharing_its_key_ring()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-11", "key-11"), ada, Ct);
        host.Dispose();
        _wire.Answers("p-1", 3m);

        using var next = Build();
        var read = await next.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        Assert.Equal(3m, read.Value);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "MeterConnectionsDb keeps sealed credentials, but no Data Protection key ring is registered")]
    public async Task A_host_whose_model_seals_credentials_doesnt_start_without_a_key_ring(bool keyRing, string? refused)
    {
        using var host = Build(keyRing);
        await using var scope = host.Services.CreateAsyncScope();

        var problems = await new SealedAtStart<MeterConnectionsDb>().ProblemsAsync(scope.ServiceProvider, Ct);

        if (refused is null)
        {
            Assert.Empty(problems);
        }
        else
        {
            Assert.Contains(refused, Assert.Single(problems), StringComparison.Ordinal);
        }
    }

    /// <summary>The client a token was exchanged for, from the Basic authorization the endpoint was sent.</summary>
    private static string ClientOf(string? authorization) =>
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(authorization!["Basic ".Length..])).Split(':')[0];

    [Fact]
    public async Task Each_connection_is_its_own_client_its_token_kept_for_it_and_its_sends_recorded_as_it()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        _ledger.Token = body => Task.FromResult(LedgerWire.Issued($"token-{Guid.NewGuid():N}", 3600));
        await dispatcher.SendAsync(new ConnectLedger(first, tenant, "client-a", "secret-a"), ada, Ct);
        await dispatcher.SendAsync(new ConnectLedger(second, tenant, "client-b", "secret-b"), ada, Ct);

        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, first), ada, Ct);
        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, first), ada, Ct);
        var read = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, second), ada, Ct);

        Assert.Equal(5m, read.Value);
        Assert.Equal(["client-a", "client-b"], _ledger.Exchanges.Select(e => ClientOf(e.Authorization)));
        Assert.Equal(3, _ledger.Calls.Count());
        Assert.Equal(2, _ledger.Calls.Select(c => c.Authorization).Distinct().Count());
        Assert.Equal($"public.{MeterConnectionsDb.LedgerTable}/{first:D}|public.{MeterConnectionsDb.LedgerTable}/{first:D}|public.{MeterConnectionsDb.LedgerTable}/{second:D}",
            await postgres.TextAsync("select string_agg(connection, '|' order by at, id) from levee_billed_send where scope = $1 and provider = 'tenant_ledger'", tenant));
    }

    [Fact]
    public async Task A_token_the_vendor_refuses_is_had_again_from_the_connections_client_and_the_resend_linked()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        var issued = 0;
        _ledger.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{++issued}", 3600));
        _ledger.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
            : LedgerWire.Json(System.Net.HttpStatusCode.OK, """{"balance":7}"""));
        await dispatcher.SendAsync(new ConnectLedger(id, tenant, "client-c", "secret-c"), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);

        Assert.Equal(7m, read.Value);
        Assert.Equal(2, _ledger.Exchanges.Count());
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1 and retry_of is not null", tenant));
    }

    [Fact]
    public async Task A_rotated_client_is_another_client_never_served_the_old_ones_token()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _ledger.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Guid.NewGuid():N}", 3600));
        await dispatcher.SendAsync(new ConnectLedger(id, tenant, "client-d", "old-secret"), ada, Ct);
        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);

        await dispatcher.SendAsync(new ConnectLedger(id, tenant, "client-d", "new-secret"), ada, Ct);
        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);

        Assert.Equal(["client-d:old-secret", "client-d:new-secret"], _ledger.Exchanges.Select(e =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(e.Authorization!["Basic ".Length..]))));
    }

    [Fact]
    public async Task A_warm_token_isnt_sent_for_a_connection_whose_credential_no_longer_opens()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var (id, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        _ledger.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Guid.NewGuid():N}", 3600));
        await dispatcher.SendAsync(new ConnectLedger(id, tenant, "client-e", "secret-e"), ada, Ct);
        await dispatcher.SendAsync(new ConnectLedger(other, tenant, "client-f", "secret-f"), ada, Ct);
        await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);
        await postgres.ExecuteAsync($"update {MeterConnectionsDb.LedgerTable} t set client = f.client from {MeterConnectionsDb.LedgerTable} f where f.id = '{other}' and t.id = '{id}'");

        var read = await dispatcher.SendAsync(new ReadLedgerStatement(tenant, id), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnreadable, read.Error?.Code);
        Assert.Single(_ledger.Exchanges);
        Assert.Single(_ledger.Calls);
    }

    [Fact]
    public async Task A_connections_token_endpoint_in_the_clear_is_refused_at_start()
    {
        using var host = Build(tokenUrl: "http://auth.ledger.test/oauth2/token");
        await using var scope = host.Services.CreateAsyncScope();

        var check = host.Services.GetServices<ILeveeStartCheck>().Single(c => c.GetType().Name == "ClientCredentialsAtStart");

        var problems = await check.ProblemsAsync(scope.ServiceProvider, Ct);

        Assert.Contains("tenant_ledger", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_isnt_opened_for_an_address_the_provider_wasnt_registered_with()
    {
        await TableAsync();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        var id = Guid.CreateVersion7();
        using (var host = Build())
        {
            await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ConnectMeter(id, tenant, "acct-12", "key-12"), ada, Ct);
        }
        using var moved = Build(meterMovedTo: "https://elsewhere.test/");

        var read = await moved.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Refused("not the https address metered was registered with");
        Assert.Empty(_wire.Accounts);
        Assert.Equal(0, await SendsAsync(tenant));
    }

    [Fact]
    public async Task A_sealed_credential_an_exchange_hands_back_is_opened_as_any_is()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        _wire.Answers("p-1", 4m);
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-13", "key-13"), ada, Ct);

        var read = await dispatcher.SendAsync(new ReadMeterExchangedSealed(tenant, "p-1", id), ada, Ct);

        Assert.Equal(4m, read.Value);
        Assert.Equal(("acct-13", "key-13"), Assert.Single(_wire.Accounts));
        Assert.Equal($"public.{MeterConnectionsDb.Table}/{id:D}", await postgres.TextAsync("select connection from levee_billed_send where scope = $1", tenant));
    }

    [Fact]
    public async Task A_key_the_ring_cant_reach_now_refuses_the_send_as_one_to_try_again_and_nothing_is_sent()
    {
        var (host, dispatcher, tenant, ada) = await StartAsync();
        using var _ = host;
        var id = Guid.CreateVersion7();
        await dispatcher.SendAsync(new ConnectMeter(id, tenant, "acct-14", "key-14"), ada, Ct);
        Keys.Unreachable = true;

        var read = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);
        Keys.Unreachable = false;
        Keys.UnreachableAsMade = true;
        var made = await dispatcher.SendAsync(new ReadMeterWith(tenant, "p-1", id), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialUnavailable, read.Error?.Code);
        Assert.Equal(ErrorKind.Unavailable, read.Error!.Kind);
        Assert.True(read.Error.Transient);
        Assert.Equal(LeveeErrors.ProviderCredentialUnavailable, made.Error?.Code);
        Assert.Empty(_wire.Accounts);
        Assert.Equal(0, await SendsAsync(tenant));
        Assert.Equal([CredentialOpened.Unavailable, CredentialOpened.Unavailable], (await _heard.AtLeastAsync(2)).Select(o => o.Outcome).Order());
    }
}
