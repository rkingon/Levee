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
public sealed class SealedCredentialTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    private readonly DirectoryInfo _ring = Directory.CreateTempSubdirectory("levee-ring-");

    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
        _ring.Delete(recursive: true);
    }

    private IHost Build(bool keyRing = true, string application = "levee-sealed-tests")
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<MeterConnectionsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<MeterConnectionsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (keyRing)
        {
            builder.Services.AddDataProtection().SetApplicationName(application).PersistKeysToFileSystem(_ring);
        }
        builder.Services.AddLeveeProvider<MeteredApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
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

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Assert.False(read.Error!.Transient);
        Refused("credential doesn't open"); 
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

        Assert.Equal(LeveeErrors.Internal, region.Error?.Code);
        Refused("has no Region, which the send puts on the wire"); 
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
}
