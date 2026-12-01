using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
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

/// <summary>Grants kept in memory, as a durable store's would be, with a ring of their own or none: a node's ring apart from the fixture's.</summary>
internal sealed class DurableGrants(bool ring) : IProviderGrantStore, IProviderGrantRing
{
    private readonly ProviderGrantsInMemory _grants = new ServiceCollection().AddLeveeProviderGrantsInMemory();

    private IProviderGrantRing Ring => _grants;

    public bool Durable => true;

    public Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct) => _grants.ReadAsync(key, ct);

    public Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct) => _grants.LeaseAsync(key, hold, ct);

    public IReadOnlyList<string> Elements() => Ring.Elements();

    public void Add(string name, string element) => Ring.Add(name, element);

    public Task<IAsyncDisposable> HoldAsync(CancellationToken ct) => Ring.HoldAsync(ct);

    public string Where() => Ring.Where();

    /// <summary>The store as a composition sees it: a ring beside its grants, or only the grants.</summary>
    public IProviderGrantStore Registered => ring ? this : new Only(this);

    private sealed class Only(DurableGrants grants) : IProviderGrantStore
    {
        public bool Durable => true;

        public Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct) => grants.ReadAsync(key, ct);

        public Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct) => grants.LeaseAsync(key, hold, ct);
    }
}

/// <summary>Vendors' OAuth grants in Levee's schema, as the app's own role reaches them.</summary>
public sealed class ProviderGrantStoreTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The key-encryption key every node of these tests has, as production's would.</summary>
    private static readonly X509Certificate2 Kek = Certificate("levee-tests");

    private readonly LedgerWire _wire = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    private static X509Certificate2 Certificate(string name)
    {
        using var rsa = RSA.Create(2048);
        return new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>The key ring as production keeps it: named, and its keys protected by a key-encryption key every node has.</summary>
    private static void Protected(IDataProtectionBuilder keys) => keys.SetApplicationName("levee-tests").ProtectKeysWithCertificate(Kek);

    private IHost Build(string? app = null, Action<IServiceCollection>? more = null, Func<IServiceProvider, NpgsqlDataSource>? jobs = null,
        OAuthGrant grant = OAuthGrant.RefreshToken, Action<IServiceCollection>? database = null, string environment = "Production",
        Action<IDataProtectionBuilder>? keys = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        // As production's container, in Development too: this assembly's other probes register handlers it doesn't compose.
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions()));
        (keys ?? Protected)(builder.Services.AddDataProtection());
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
            .AddLedgerOAuth(o => o.Grant = grant);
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
        await using var ring = new NpgsqlCommand("select count(*) from levee_key_ring", app);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));
        var keys = await Assert.ThrowsAsync<PostgresException>(() => ring.ExecuteScalarAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, keys.SqlState);
    }

    [Fact]
    public async Task A_grant_is_kept_encrypted_and_the_key_ring_beside_it_protected_by_the_apps_key_encryption_key()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-value-1", 3600, "refresh-value-1"));
        await dispatcher.SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-value-0"), ada, Ct);

        var balance = await dispatcher.SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);

        Assert.Equal(5m, balance.Value);
        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using (var grant = new NpgsqlCommand("select grant_value from levee_provider_grant where scope = $1", owner) { Parameters = { new() { Value = tenant } } })
        {
            Assert.DoesNotMatch("refresh-value|token-value", Encoding.UTF8.GetString((byte[])(await grant.ExecuteScalarAsync(Ct))!));
        }
        await using var ring = new NpgsqlCommand("select element from levee_key_ring", owner);
        await using var elements = await ring.ExecuteReaderAsync(Ct);
        var keys = new List<string>();
        while (await elements.ReadAsync(Ct))
        {
            keys.Add(elements.GetString(0));
        }
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Contains("<encryptedSecret", k, StringComparison.Ordinal));
        Assert.All(keys, k => Assert.DoesNotContain("<masterKey", k, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_outside_development_doesnt_start_until_the_key_ring_is_protected_and_the_app_named()
    {
        // Development's ring is its own: one it kept unprotected isn't production's.
        var development = new DurableGrants(ring: true);
        var production = new DurableGrants(ring: true);
        static Action<IServiceCollection> Kept(DurableGrants store) => services => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        using var bare = Build(more: Kept(production), keys: _ => { });
        using var developing = Build(more: Kept(development), keys: _ => { }, environment: "Development");
        using var named = Build(more: Kept(production), keys: k => k.SetApplicationName("levee-tests"));
        using var blank = Build(more: Kept(production), keys: k => k.Services.Configure<DataProtectionOptions>(o => o.ApplicationDiscriminator = " ").AddDataProtection().ProtectKeysWithCertificate(Kek));
        using var held = Build(more: Kept(production));

        var refused = await Record.ExceptionAsync(() => bare.StartAsync(Ct));
        var unprotected = await Record.ExceptionAsync(() => named.StartAsync(Ct));
        var unnamed = await Record.ExceptionAsync(() => blank.StartAsync(Ct));
        await developing.StartAsync(Ct);
        await developing.StopAsync(Ct);
        await held.StartAsync(Ct);
        await held.StopAsync(Ct);

        Assert.Contains("ledger authenticates by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and the ring's keys are kept unprotected",
            refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("and no application name is set, so Data Protection tells this app apart by its directory", refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("the ring's keys are kept unprotected", unprotected?.Message ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("no application name is set", unprotected?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("and the app's Data Protection name is blank", unnamed?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_outside_development_doesnt_start_on_keys_development_kept_unprotected_until_theyre_taken_out()
    {
        var (app, jobs) = await postgres.DatabaseWithJobsAsync("development_ring");
        using (var developing = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs), environment: "Development", keys: k => k.SetApplicationName("levee-tests")))
        {
            await developing.StartAsync(Ct);
            await developing.StopAsync(Ct);
        }
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = "development_ring" }.ConnectionString);
        await owner.OpenAsync(Ct);
        await using var named = new NpgsqlCommand("select name from levee_key_ring", owner);
        var plain = (string)(await named.ExecuteScalarAsync(Ct))!;
        using var production = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs));

        var refused = await Record.ExceptionAsync(() => production.StartAsync(Ct));
        var fix = refused?.Message is { } message ? message[message.IndexOf("delete from public.levee_key_ring", StringComparison.Ordinal)..] : "";
        fix = fix[..(fix.IndexOf("')", StringComparison.Ordinal) + 2)];
        await using (var delete = new NpgsqlCommand(fix, owner))
        {
            await delete.ExecuteNonQueryAsync(Ct);
        }
        using var again = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs));
        await again.StartAsync(Ct);
        await again.StopAsync(Ct);

        Assert.Contains($"and 1 of the ring's keys ({plain["key-".Length..]}) are kept with their secret in the clear", refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("as the owner of public.levee_key_ring, delete from public.levee_key_ring where name in (", refused?.Message ?? "", StringComparison.Ordinal);
        await using var ring = new NpgsqlCommand("select element from levee_key_ring", owner);
        Assert.Contains("<encryptedSecret", (string)(await ring.ExecuteScalarAsync(Ct))!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_outside_development_doesnt_start_on_a_key_null_xml_encryptor_wrapped_in_the_clear()
    {
        var store = new DurableGrants(ring: true);
        void Kept(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        using (var wrapped = Build(more: Kept, environment: "Development",
            keys: k => k.SetApplicationName("levee-tests").Services.Configure<KeyManagementOptions>(o => o.XmlEncryptor = new NullXmlEncryptor())))
        {
            await wrapped.StartAsync(Ct);
            await wrapped.StopAsync(Ct);
        }
        var key = Assert.Single(store.Elements());
        using var production = Build(more: Kept);

        var refused = await Record.ExceptionAsync(() => production.StartAsync(Ct));

        Assert.Contains("NullXmlDecryptor", key, StringComparison.Ordinal);
        Assert.Contains("and 1 of the ring's keys (", refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("are kept with their secret in the clear", refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("as the owner of the in-memory store", refused?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_whose_grants_would_be_protected_by_a_provider_of_their_own_doesnt_start()
    {
        var store = new DurableGrants(ring: true);
        void Kept(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        using var ephemeral = Build(more: Kept, keys: k => Protected(k.UseEphemeralDataProtectionProvider()));
        using var ringed = Build(more: Kept);

        var refused = await Record.ExceptionAsync(() => ephemeral.StartAsync(Ct));
        await ringed.StartAsync(Ct);
        await ringed.StopAsync(Ct);

        Assert.Contains("and grants would be protected by an IDataProtectionProvider, EphemeralDataProtectionProvider, that doesn't use the key ring the app keeps",
            refused?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_with_key_generation_off_doesnt_start_on_a_ring_with_no_key_in_use_and_makes_none()
    {
        var store = new DurableGrants(ring: true);
        void Kept(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        static void Off(IDataProtectionBuilder keys)
        {
            Protected(keys);
            keys.Services.Configure<KeyManagementOptions>(o => o.AutoGenerateKeys = false);
        }
        using var off = Build(more: Kept, keys: Off);
        using var on = Build(more: Kept);
        using var offAgain = Build(more: Kept, keys: Off);

        var refused = await Record.ExceptionAsync(() => off.StartAsync(Ct));
        var empty = store.Elements().Count;
        await on.StartAsync(Ct);
        await on.StopAsync(Ct);
        await offAgain.StartAsync(Ct);
        await offAgain.StopAsync(Ct);

        Assert.Contains("and the ring has no key in use while KeyManagementOptions.AutoGenerateKeys is off", refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Equal(0, empty);
    }

    [Fact]
    public async Task A_host_whose_grant_connections_pool_holds_one_connection_starts()
    {
        using var host = Build(new NpgsqlConnectionStringBuilder(postgres.App) { MaxPoolSize = 1, Timeout = 3 }.ConnectionString);

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_host_outside_development_doesnt_start_on_a_key_ring_each_node_keeps()
    {
        var store = new DurableGrants(ring: false);
        void Kept(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        var directory = Directory.CreateTempSubdirectory("levee-keys-");
        try
        {
            using var own = Build(more: Kept);
            using var shared = Build(more: Kept, keys: k => Protected(k.PersistKeysToFileSystem(directory)));

            var refused = await Record.ExceptionAsync(() => own.StartAsync(Ct));
            await shared.StartAsync(Ct);
            await shared.StopAsync(Ct);

            Assert.Contains("ledger authenticates by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and no repository keeps the ring",
                refused?.Message ?? "", StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_node_without_the_rings_key_encryption_key_doesnt_start_and_adds_no_key_of_its_own()
    {
        var store = new DurableGrants(ring: true);
        void Kept(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton(store.Registered));
        using var first = Build(more: Kept);
        await first.StartAsync(Ct);
        var key = first.Services.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90)).KeyId;
        await first.StopAsync(Ct);
        var ring = store.Elements().Count;
        using var stranger = Build(more: Kept, keys: k => k.SetApplicationName("levee-tests").ProtectKeysWithCertificate(Certificate("another")));
        using var again = Build(more: Kept);

        var refused = await Record.ExceptionAsync(() => stranger.StartAsync(Ct));
        await again.StartAsync(Ct);
        await again.StopAsync(Ct);

        Assert.Contains($"ledger authenticates by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and this node can't unprotect {ring} of the ring's keys (",
            refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains(key.ToString(), refused?.Message ?? "", StringComparison.Ordinal);
        Assert.Equal(ring, store.Elements().Count);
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

        using var fresh = Build();
        var again = await fresh.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal(5m, again.Value);
        Assert.Single(_wire.Exchanges);
        Assert.Equal(["Bearer token-1", "Bearer token-1"], _wire.Calls.Select(c => c.Authorization));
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
    public async Task Nodes_starting_at_once_on_an_empty_ring_make_one_key_and_read_each_others_grants_at_once()
    {
        var (app, jobs) = await postgres.DatabaseWithJobsAsync("empty_ring");
        using var first = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs));
        using var second = Build(app, jobs: _ => NpgsqlDataSource.Create(jobs));
        var (tenant, ada) = NewTenant();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));

        await Task.WhenAll(first.StartAsync(Ct), second.StartAsync(Ct));
        DataProtection.ReloadsForNoUnknownKey(first.Services);
        DataProtection.ReloadsForNoUnknownKey(second.Services);
        await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ConnectLedger(tenant, "conn-1", "refresh-1"), ada, Ct);
        await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ConnectLedger(tenant, "conn-2", "refresh-2"), ada, Ct);
        await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);
        await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-2"), ada, Ct);
        var theirs = await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-1"), ada, Ct);
        var others = await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadLedger(tenant, "conn-2"), ada, Ct);
        await Task.WhenAll(first.StopAsync(Ct), second.StopAsync(Ct));

        Assert.Equal((5m, 5m), (theirs.Value, others.Value));
        Assert.Equal(2, _wire.Exchanges.Count());
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = "empty_ring" }.ConnectionString);
        await owner.OpenAsync(Ct);
        await using var keys = new NpgsqlCommand("select count(*) from levee_key_ring", owner);
        Assert.Equal(1L, await keys.ExecuteScalarAsync(Ct));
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
    /// table's ACL as any other, on the grants' table and the key ring's.
    /// </summary>
    [Theory]
    [InlineData("levee_provider_grant", "grant select on public.{0} to app")]
    [InlineData("levee_provider_grant", "do $$ begin if current_setting('server_version_num')::int >= 170000 then execute 'grant maintain on public.{0} to app'; else execute 'grant trigger on public.{0} to app'; end if; end $$")]
    [InlineData("levee_provider_grant", "grant update (version) on public.{0} to app")]
    [InlineData("levee_key_ring", "grant select on public.{0} to app")]
    [InlineData("levee_key_ring", "do $$ begin if current_setting('server_version_num')::int >= 170000 then execute 'grant maintain on public.{0} to app'; else execute 'grant trigger on public.{0} to app'; end if; end $$")]
    [InlineData("levee_key_ring", "grant update (element) on public.{0} to app")]
    [InlineData("levee_provider_grant", "grant pg_read_all_data to app")]
    [InlineData("levee_provider_grant", "do $$ begin if current_setting('server_version_num')::int >= 170000 then execute 'grant pg_maintain to app'; else execute 'grant pg_write_all_data to app'; end if; end $$")]
    public async Task A_host_doesnt_start_where_the_runtime_role_reaches_the_grants_or_their_key_rings_table_itself(string table, string grant)
    {
        await postgres.ExecuteAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, grant, table));
        using var readable = Build();
        var refused = await Record.ExceptionAsync(() => readable.StartAsync(Ct));
        await postgres.ExecuteAsync("""
            do $$ declare r text; begin
              for r in select rolname from pg_roles where rolname in ('pg_read_all_data', 'pg_write_all_data', 'pg_maintain') loop
                execute format('revoke %I from app', r);
              end loop;
            end $$
            """);
        await postgres.ExecuteAsync(PostgresFixture.Grants);
        using var granted = Build();
        await granted.StartAsync(Ct);
        await granted.StopAsync(Ct);

        Assert.Contains($"ledger authenticates by each connection's OAuth grant, and the runtime role holds a privilege on public.{table} itself",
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
        const string refusal = "ledger authenticates by each connection's OAuth grant, kept in public.levee_provider_grant, and public's Levee schema has no levee_provider_grant, its key ring or their writers (an installation from before 0.0.1-alpha.6.1)";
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
