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
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A vendor's answer kept at its action, its tokens in Postgres, read and forgotten as the app's own role.</summary>
public sealed class KeptAnswerTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ValuerWire _wire = new();

    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    private IHost Build(bool ring = true, RecordingCache? shared = null, IDataProtectionProvider? sharedRing = null, Action<IServiceCollection>? more = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (sharedRing is not null)
        {
            builder.Services.AddSingleton(sharedRing);
        }
        else if (ring)
        {
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }
        if (shared is not null)
        {
            builder.Services.AddSingleton<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(shared);
        }
        more?.Invoke(builder.Services);
        builder.Services.AddLeveeProvider<ValuerApi>(http => http.BaseAddress = new Uri("https://valuer.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task The_tokens_are_Postgres_and_neither_a_partitions_write_nor_a_platform_write_drops_an_answer()
    {
        using var host = Build();
        Assert.IsType<PostgresKeptTokens>(host.Services.GetRequiredService<IKeptTokens>());
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var first = await dispatcher.SendAsync(new ReadValue(tenant, "1 Main St"), ada, Ct);
        Assert.True((await dispatcher.SendAsync(new TouchValues(tenant), ada, Ct)).IsSuccess);
        var platform = await dispatcher.SendAsync(new TouchPlatform(), new SystemPrincipal("ops"), Ct);
        Assert.True(platform.IsSuccess, platform.Error?.Message);
        var second = await dispatcher.SendAsync(new ReadValue(tenant, "1 Main St"), ada, Ct);

        Assert.Equal(first.Value, second.Value);
        Assert.Single(_wire.Sent);
    }

    [Fact]
    public async Task A_write_operations_second_identical_call_makes_no_send()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var first = await dispatcher.SendAsync(new ValueInWrite(tenant, "2 Main St"), ada, Ct);
        var second = await dispatcher.SendAsync(new ValueInWrite(tenant, "2 Main St"), ada, Ct);
        var read = await dispatcher.SendAsync(new ReadValue(tenant, "2 Main St"), ada, Ct);

        Assert.Equal((first.Value, first.Value), (second.Value, read.Value));
        Assert.Single(_wire.Sent);
    }

    [Fact]
    public async Task A_forget_commits_with_its_write_and_one_rolled_back_forgets_nothing()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new ReadValue(tenant, "3 Main St"), ada, Ct);
        await dispatcher.SendAsync(new ReadValue(tenant, "4 Main St"), ada, Ct);

        var refused = await dispatcher.SendAsync(new ForgetValue(tenant, "3 Main St", Refuse: true), ada, Ct);
        await dispatcher.SendAsync(new ReadValue(tenant, "3 Main St"), ada, Ct);
        Assert.Equal("probe.refused", refused.Error!.Code);
        Assert.Equal(2, _wire.Sent.Count);

        Assert.True((await dispatcher.SendAsync(new ForgetValue(tenant, "3 Main St", Refuse: false), ada, Ct)).IsSuccess);
        await dispatcher.SendAsync(new ReadValue(tenant, "3 Main St"), ada, Ct);
        await dispatcher.SendAsync(new ReadValue(tenant, "4 Main St"), ada, Ct);
        Assert.Equal(3, _wire.Sent.Count);

        Assert.True((await dispatcher.SendAsync(new ForgetValues(tenant), ada, Ct)).IsSuccess);
        await dispatcher.SendAsync(new ReadValue(tenant, "3 Main St"), ada, Ct);
        await dispatcher.SendAsync(new ReadValue(tenant, "4 Main St"), ada, Ct);
        Assert.Equal(5, _wire.Sent.Count);
    }

    [Fact]
    public async Task Two_hosts_on_one_shared_store_share_an_answer_and_the_store_shows_nothing_of_it()
    {
        var store = new RecordingCache();
        var ring = new EphemeralDataProtectionProvider();
        using var first = Build(shared: store, sharedRing: ring);
        using var second = Build(shared: store, sharedRing: ring);
        var (tenant, ada) = NewTenant();

        var asked = await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "5 Main St"), ada, Ct);
        var answered = await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "5 Main St"), ada, Ct);

        Assert.Equal(asked.Value, answered.Value);
        Assert.Single(_wire.Sent);
        var (key, value) = Assert.Single(store.Entries);
        var written = System.Text.Encoding.UTF8.GetString(value);
        Assert.DoesNotContain("Main", key + written, StringComparison.Ordinal);
        Assert.DoesNotContain(tenant, key + written, StringComparison.Ordinal);
    }

    /// <summary>A Fresh in the write that forgot, its token row held by that write: answered at once, never waiting on its own transaction.</summary>
    [Fact]
    public async Task A_fresh_after_a_forget_in_the_same_write_doesnt_wait_on_it()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        await dispatcher.SendAsync(new ForgetValues(tenant), ada, Ct);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(20));

        var fresh = await dispatcher.SendAsync(new ForgetThenFresh(tenant, "6 Main St"), ada, bounded.Token);

        Assert.True(fresh.IsSuccess, fresh.Error?.Message);
        Assert.Single(_wire.Sent);
    }

    [Fact]
    public async Task Two_fresh_answers_in_one_read_leave_its_later_calls_the_last()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var answered = await dispatcher.SendAsync(new FreshTwiceThenRead(tenant, "7 Main St"), ada, Ct);

        Assert.True(answered.IsSuccess, answered.Error?.Message);
        Assert.Equal(answered.Value[1], answered.Value[2]);
        Assert.Equal(2, _wire.Sent.Count);
    }

    /// <summary>A web Host registers .NET's in-memory distributed cache, which HybridCache keeps nothing in: this process's memory keeps the answer.</summary>
    [Fact]
    public async Task With_dotnets_in_memory_distributed_cache_registered_a_second_call_makes_no_send()
    {
        using var host = Build(more: s => s.AddDistributedMemoryCache());
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var first = await dispatcher.SendAsync(new ReadValue(tenant, "8 Main St"), ada, Ct);
        var second = await dispatcher.SendAsync(new ReadValue(tenant, "8 Main St"), ada, Ct);

        Assert.Equal(first.Value, second.Value);
        Assert.Single(_wire.Sent);
    }

    /// <summary>
    /// The store HybridCache keeps in is the keyed one <c>DistributedCacheServiceKey</c> names, whatever's registered unkeyed (a
    /// web Host's in-memory one): two hosts sharing it share the answer.
    /// </summary>
    [Fact]
    public async Task Two_hosts_on_a_keyed_shared_store_beside_dotnets_in_memory_one_share_an_answer()
    {
        var store = new RecordingCache();
        var ring = new EphemeralDataProtectionProvider();
        void Keyed(IServiceCollection s)
        {
            s.AddDistributedMemoryCache();
            s.AddKeyedSingleton<Microsoft.Extensions.Caching.Distributed.IDistributedCache>("shared", store);
            s.Configure<Microsoft.Extensions.Caching.Hybrid.HybridCacheOptions>(o => o.DistributedCacheServiceKey = "shared");
        }
        using var first = Build(sharedRing: ring, more: Keyed);
        using var second = Build(sharedRing: ring, more: Keyed);
        var (tenant, ada) = NewTenant();

        var asked = await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "10 Main St"), ada, Ct);
        var answered = await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "10 Main St"), ada, Ct);

        Assert.Equal(asked.Value, answered.Value);
        Assert.Single(_wire.Sent);
        Assert.Single(store.Entries);
    }

    /// <summary>
    /// A key naming .NET's in-memory distributed cache leaves HybridCache no shared store, whatever's registered unkeyed: this
    /// process's memory keeps the answer, held to no shared store's largest entry.
    /// </summary>
    [Fact]
    public async Task A_key_naming_dotnets_in_memory_cache_beside_an_unkeyed_shared_store_keeps_the_answer_in_this_process()
    {
        var store = new RecordingCache();
        using var host = Build(shared: store, more: s =>
        {
            s.AddKeyedSingleton<Microsoft.Extensions.Caching.Distributed.IDistributedCache>("local",
                new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(
                    new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions())));
            s.Configure<Microsoft.Extensions.Caching.Hybrid.HybridCacheOptions>(o =>
            {
                o.DistributedCacheServiceKey = "local";
                o.MaximumPayloadBytes = 64;
            });
        });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var first = await dispatcher.SendAsync(new ReadValue(tenant, "11 Main St"), ada, Ct);
        var second = await dispatcher.SendAsync(new ReadValue(tenant, "11 Main St"), ada, Ct);

        Assert.Equal(first.Value, second.Value);
        Assert.Single(_wire.Sent);
        Assert.Empty(store.Entries);
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("is over the store's largest entry", StringComparison.Ordinal));
    }

    /// <summary>
    /// HybridCache passes over .NET's in-memory distributed cache only beside .NET's own memory cache: beside an app's own, it
    /// keeps in it, so hosts handed one instance share an answer.
    /// </summary>
    [Fact]
    public async Task Dotnets_in_memory_distributed_cache_beside_an_apps_own_memory_cache_is_the_store_kept_in()
    {
        var store = new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(
            new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions()));
        var ring = new EphemeralDataProtectionProvider();
        void Own(IServiceCollection s)
        {
            s.AddSingleton<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(store);
            s.Replace(ServiceDescriptor.Singleton<Microsoft.Extensions.Caching.Memory.IMemoryCache>(new OwnMemoryCache()));
        }
        using var first = Build(sharedRing: ring, more: Own);
        using var second = Build(sharedRing: ring, more: Own);
        var (tenant, ada) = NewTenant();

        var asked = await first.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "12 Main St"), ada, Ct);
        var answered = await second.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, "12 Main St"), ada, Ct);

        Assert.Equal(asked.Value, answered.Value);
        Assert.Single(_wire.Sent);
    }

    private sealed class OwnMemoryCache : Microsoft.Extensions.Caching.Memory.IMemoryCache
    {
        private readonly Microsoft.Extensions.Caching.Memory.MemoryCache _inner = new(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

        public Microsoft.Extensions.Caching.Memory.ICacheEntry CreateEntry(object key) => _inner.CreateEntry(key);

        public void Remove(object key) => _inner.Remove(key);

        public bool TryGetValue(object key, out object? value) => _inner.TryGetValue(key, out value);

        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public async Task An_answer_over_the_shared_stores_largest_entry_is_answered_not_kept_and_said_once()
    {
        var store = new RecordingCache();
        using var host = Build(shared: store, more: s => s.Configure<Microsoft.Extensions.Caching.Hybrid.HybridCacheOptions>(o => o.MaximumPayloadBytes = 64));
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var first = await dispatcher.SendAsync(new ReadValue(tenant, "9 Main St"), ada, Ct);
        var second = await dispatcher.SendAsync(new ReadValue(tenant, "9 Main St"), ada, Ct);
        await dispatcher.SendAsync(new ReadValue(tenant, "9 Main St"), ada, Ct);

        Assert.True(first.IsSuccess && second.IsSuccess);
        Assert.Equal(3, _wire.Sent.Count);
        Assert.Empty(store.Entries);
        Assert.Single(_logs.Entries, e => e.Message.Contains("is over the store's largest entry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_runtime_role_reaches_the_tokens_through_their_functions_alone()
    {
        await using var app = NpgsqlDataSource.Create(postgres.App);
        await using var read = app.CreateCommand("select count(*) from levee_kept_token");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task A_host_with_a_kept_action_and_no_key_ring_doesnt_start()
    {
        using var host = Build(ring: false);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("valuer keeps vendors' answers (valuer value, valuer value.fresh)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_with_a_kept_action_whose_role_isnt_granted_the_refresh_doesnt_start()
    {
        await postgres.ExecuteAsync("revoke execute on function levee_kept_refresh(bytea, bytea, uuid, uuid) from app");
        try
        {
            using var host = Build();

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

            Assert.Contains("valuer value, valuer value.fresh are kept, and the runtime role isn't granted", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_kept_refresh(bytea, bytea, uuid, uuid) to app");
        }
    }
}

/// <summary>A store every process shares, as the app registers one, holding what it's handed where a test can read it.</summary>
internal sealed class RecordingCache : Microsoft.Extensions.Caching.Distributed.IDistributedCache
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _kept = new(StringComparer.Ordinal);

    public IReadOnlyList<(string Key, byte[] Value)> Entries => [.. _kept.Select(e => (e.Key, e.Value))];

    public byte[]? Get(string key) => _kept.GetValueOrDefault(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));

    public void Refresh(string key)
    {
    }

    public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

    public void Remove(string key) => _kept.TryRemove(key, out _);

    public Task RemoveAsync(string key, CancellationToken token = default)
    {
        Remove(key);
        return Task.CompletedTask;
    }

    public void Set(string key, byte[] value, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions options) => _kept[key] = value;

    public Task SetAsync(string key, byte[] value, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        Set(key, value, options);
        return Task.CompletedTask;
    }
}
