using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Generated;
using Levee.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>A vendor whose lookups are paid for and good for weeks: its answers kept at the action, as the reply decides.</summary>
[Provider("appraiser", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed partial class Appraiser(ProviderClient<Appraiser> vendor)
{
    [ProviderAction("detail", Acts.Reads, Billed = true, Keeps = true)]
    public Task<Result<Valuation?>> DetailAsync(string address, ProviderCredential? key, CancellationToken ct, bool fresh = false) =>
        vendor.SendAsync(Detail(address, key, fresh), static reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<Valuation>().Map<Valuation?>(v => v).KeepFor(TimeSpan.FromDays(14)),
            HttpStatusCode.NotFound => reply.KeepFor<Valuation?>(null, TimeSpan.FromDays(1)),
            HttpStatusCode.Accepted => reply.Read<Valuation>().Map<Valuation?>(v => v),
            _ => reply.Unexpected(),
        }, ct);

    [ProviderAction("shared", Acts.Reads, Keeps = true, KeepsAcrossScopes = true)]
    public Task<Result<Valuation>> SharedAsync(string address, ProviderCredential? key, CancellationToken ct) =>
        vendor.SendAsync(Detail(address, key, fresh: false), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(7)), ct);

    [ProviderAction("search", Acts.Reads, Keeps = true)]
    public Task<Result<Valuation>> SearchAsync(Area area, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Post("search", area), static reply => reply.Read<Valuation>().KeepFor(TimeSpan.FromDays(7)), ct);

    [ProviderAction("person", Acts.Reads, Keeps = true)]
    public Task<Result<Owner>> OwnerAsync(string address, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get($"owners/{Uri.EscapeDataString(address)}"), static reply => reply.Read<Owner>().KeepFor(TimeSpan.FromDays(7)), ct);

    [ProviderAction("capturing", Acts.Reads, Keeps = true)]
    public Task<Result<Valuation>> CapturingAsync(string caller, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get("avm/x"), reply => reply.Read<Valuation>().Map(v => v with { Address = caller }).KeepFor(TimeSpan.FromDays(1)), ct);

    [ProviderAction("streamed", Acts.Reads, Keeps = true)]
    public Task<Result<ProviderStream<Valuation>>> StreamedAsync(CancellationToken ct) => vendor.StreamAsync<Valuation>(ProviderRequest.Get("avm/stream"), ct);

    public Task<Result<Unit>> ForgetRowAsync(ProviderCredential key, CancellationToken ct) => vendor.ForgetAsync(key, ct);

    public Task<Result<Unit>> ForgetOwnAsync(CancellationToken ct) => vendor.ForgetAsync(ct);

    public Task<Result<Unit>> ForgetDetailAsync(string address, ProviderCredential? key, CancellationToken ct) =>
        vendor.ForgetAsync(nameof(DetailAsync), Detail(address, key, fresh: false), ct);

    public Task<Result<Unit>> ForgetSharedAsync(string address, CancellationToken ct) => vendor.ForgetAsync(nameof(SharedAsync), Detail(address, null, fresh: false), ct);

    private static ProviderRequest Detail(string address, ProviderCredential? key, bool fresh)
    {
        var request = ProviderRequest.Get($"avm/{Uri.EscapeDataString(address)}");
        request = fresh ? request.Fresh() : request;
        return key is null ? request : request.WithCredential(key);
    }
}

internal sealed record Valuation(string Address, decimal Value);

internal sealed record Area(string Zip);

internal sealed record Owner(string Address, [property: Personal] string Name);

internal enum Grade : ulong
{
    Low = 1,
    High = ulong.MaxValue,
}

internal sealed record Graded(Grade Grade);

/// <summary>
/// A provider action keeps a vendor's answer for the time its reply decides, looked up at the send after every hold, keyed by
/// scope, holder, credential row and request, sealed in the store, forgotten by row or by request.
/// </summary>
public sealed class KeptAnswerTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();
    private readonly Ledger _ledger;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly KeptTokensInMemory _tokens = new();
    private readonly KeptStoreInMemory _store;
    private readonly IDataProtectionProvider _ring = new EphemeralDataProtectionProvider();
    private readonly ObservedBuffer _buffer = new("test", 100, new DrainFilter().Takes);

    public KeptAnswerTests()
    {
        _ledger = new Ledger(_transport);
        _store = new KeptStoreInMemory(_time);
    }

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Found = """{"address":"1 Main St","value":350000}""";

    private ServiceProvider Services(IDataProtectionProvider? ring = null, IKeptStore? store = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IBilledSendLedger>(_ledger);
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        services.AddSingleton<IKeptTokens>(_tokens);
        services.AddSingleton(store ?? _store);
        services.AddSingleton(ring ?? _ring);
        services.AddSingleton(new ObservedEvents([_buffer], "9.9.9"));
        more?.Invoke(services);
        services.AddLeveeProvider<Appraiser>(http => http.BaseAddress = new Uri("https://appraiser.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        return services.BuildServiceProvider();
    }

    private Appraiser Appraiser(IDataProtectionProvider? ring = null, IKeptStore? store = null) => Services(ring, store).GetRequiredService<Appraiser>();

    private static OperationContext Reading(string tenant = "acme", string? holder = null) =>
        new(new Member("ada", tenant), LeveeComposition.Catalog.Find("probe.tenant_price")!, new WorkScope(tenant, ReadOnly: true) { Holder = holder }, DateTimeOffset.UnixEpoch)
        {
            Unit = new FakeUnitOfWork(new Store(), new WorkScope(tenant, ReadOnly: true), Unwitnessed.Instance),
        };

    private static OperationContext Writing(string tenant = "acme") =>
        new(new Member("ada", tenant), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope(tenant, ReadOnly: false), DateTimeOffset.UnixEpoch)
        {
            Unit = new FakeUnitOfWork(new Store(), new WorkScope(tenant, ReadOnly: false), Unwitnessed.Instance),
        };

    private static OperationContext Platform() =>
        new(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope(null, ReadOnly: false), DateTimeOffset.UnixEpoch)
        {
            Unit = new FakeUnitOfWork(new Store(), new WorkScope(null, ReadOnly: false), Unwitnessed.Instance),
        };

    private static async Task<T> In<T>(OperationContext context, Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(context))
        {
            return await send();
        }
    }

    /// <summary>A tenant's key, sealed on its connection's row and loaded by <paramref name="context"/>'s unit.</summary>
    private ProviderCredential Key(OperationContext context, Guid row, string column = "key", string key = "k-1")
    {
        var slot = new SealedSlot("app", "public", "connections", column, row);
        var plain = SealedPayloadOf(key);
        var ciphertext = _ring.CreateProtector(slot.Purposes).Protect(plain);
        var sealedKey = (Sealed<PrintedKey>)((ISealed)Sealed<PrintedKey>.Read(ciphertext)).Bind(ciphertext, slot, context.Unit, typeof(object), null, platform: false, withheld: false);
        return ProviderCredential.Header(sealedKey, "X-Api-Key", k => k.Key);
    }

    private static byte[] SealedPayloadOf(string key) => ((ISealed)Sealed.Of(new PrintedKey("acct", key))).Pending!;

    private List<ProductEvent> Saved()
    {
        var saved = new List<ProductEvent>();
        while (_buffer.Reader.TryRead(out var observed))
        {
            if (observed.Provider?.Outcome == "saved")
            {
                saved.Add(observed);
            }
        }
        return saved;
    }

    [Fact]
    public async Task A_second_identical_call_makes_no_send_and_is_answered_what_was_kept()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        var row = Guid.NewGuid();

        var first = await In(Reading(), () => { var c = AmbientOperation.Current as OperationContext; return appraiser.DetailAsync("1 Main St", Key(c!, row), Ct); });
        var second = await In(Reading(), () => { var c = AmbientOperation.Current as OperationContext; return appraiser.DetailAsync("1 Main St", Key(c!, row), Ct); });

        Assert.Equal(new Valuation("1 Main St", 350000), first.Value);
        Assert.Equal(first.Value, second.Value);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_write_operations_second_identical_call_makes_no_send()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        var row = Guid.NewGuid();

        for (var i = 0; i < 2; i++)
        {
            var writing = Writing();
            Assert.True((await In(writing, () => appraiser.DetailAsync("1 Main St", Key(writing, row), Ct))).IsSuccess);
        }

        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task Another_scope_holder_row_column_or_request_makes_its_own_send()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        var row = Guid.NewGuid();
        async Task Ask(OperationContext context, Guid at, string column = "key", string address = "1 Main St") =>
            Assert.True((await In(context, () => appraiser.DetailAsync(address, Key(context, at, column), Ct))).IsSuccess);

        await Ask(Reading("acme"), row);
        await Ask(Reading("globex"), row);
        await Ask(Reading("acme", holder: "team-1"), row);
        await Ask(Reading("acme"), Guid.NewGuid());
        await Ask(Reading("acme"), row, column: "ledger_key");
        await Ask(Reading("acme"), row, address: "2 Main St");
        await Ask(Reading("acme"), row);

        Assert.Equal(6, _transport.Sent.Count);
    }

    [Fact]
    public async Task Another_body_makes_its_own_send()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();

        await In(Reading(), () => appraiser.SearchAsync(new Area("10001"), Ct));
        await In(Reading(), () => appraiser.SearchAsync(new Area("10002"), Ct));
        await In(Reading(), () => appraiser.SearchAsync(new Area("10001"), Ct));

        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_credential_rotated_on_its_row_still_hits()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        var row = Guid.NewGuid();

        var first = Reading();
        await In(first, () => appraiser.DetailAsync("1 Main St", Key(first, row, key: "old"), Ct));
        var rotated = Reading();
        var second = await In(rotated, () => appraiser.DetailAsync("1 Main St", Key(rotated, row, key: "new"), Ct));

        Assert.True(second.IsSuccess);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task Found_and_not_found_expire_on_their_own_times_and_failures_are_asked_again()
    {
        _transport.Then(HttpStatusCode.OK, Found).Then(HttpStatusCode.NotFound).Then(HttpStatusCode.BadRequest).Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();

        await In(Reading(), () => appraiser.DetailAsync("found", null, Ct));
        var none = await In(Reading(), () => appraiser.DetailAsync("none", null, Ct));
        var failed = await In(Reading(), () => appraiser.DetailAsync("failed", null, Ct));
        await In(Reading(), () => appraiser.DetailAsync("failed", null, Ct));
        Assert.Null(none.Value);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, failed.Error!.Code);
        Assert.Equal(4, _transport.Sent.Count);

        _time.Advance(TimeSpan.FromDays(2));
        await In(Reading(), () => appraiser.DetailAsync("found", null, Ct));
        await In(Reading(), () => appraiser.DetailAsync("none", null, Ct));
        Assert.Equal(5, _transport.Sent.Count);

        _time.Advance(TimeSpan.FromDays(13));
        await In(Reading(), () => appraiser.DetailAsync("found", null, Ct));
        Assert.Equal(6, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_success_read_without_KeepFor_is_answered_and_not_kept()
    {
        _transport.Then(HttpStatusCode.Accepted, Found);
        var appraiser = Appraiser();

        await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct));
        await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct));

        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_store_that_fails_a_corrupt_entry_and_a_lost_ring_are_each_a_miss_and_a_successful_call()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var failing = new FailingStore();
        var down = await In(Reading(), () => Appraiser(store: failing).DetailAsync("1 Main St", null, Ct));
        Assert.True(down.IsSuccess);

        var appraiser = Appraiser();
        await In(Reading(), () => appraiser.DetailAsync("2 Main St", null, Ct));
        _store.Corrupt();
        var corrupt = await In(Reading(), () => appraiser.DetailAsync("2 Main St", null, Ct));
        Assert.True(corrupt.IsSuccess);

        var lostRing = await In(Reading(), () => Appraiser(ring: new EphemeralDataProtectionProvider()).DetailAsync("2 Main St", null, Ct));
        Assert.True(lostRing.IsSuccess);

        Assert.Equal(4, _transport.Sent.Count);
        Assert.DoesNotContain(_logs.Written, w => w.Contains("Main St", StringComparison.Ordinal) || w.Contains("350000", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Concurrent_misses_make_one_send()
    {
        var release = new TaskCompletionSource();
        _transport.Then(async (_, _) =>
        {
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Found, Encoding.UTF8, "application/json") };
        });
        var services = Services();
        var calls = Enumerable.Range(0, 5).Select(_ => Task.Run(() => In(Reading(), () => services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, Ct)), Ct)).ToList();
        var fills = services.GetRequiredService<KeptFills>();
        while (fills.Waiting < 4)
        {
            await Task.Delay(5, Ct);
        }
        release.SetResult();

        var answered = await Task.WhenAll(calls);

        Assert.All(answered, a => Assert.Equal(350000, a.Value!.Value));
        Assert.Single(_transport.Sent);
    }

    /// <summary>
    /// A send that asks its own key again while it leads its fill (its transport, here) is never made to wait on that fill,
    /// which only it can end: it's sent, and the outer send is answered.
    /// </summary>
    [Fact]
    public async Task A_send_that_asks_its_own_key_while_it_leads_never_waits_on_itself()
    {
        var services = Services();
        var reentered = 0;
        _transport.Then(async (_, ct) =>
        {
            if (Interlocked.Increment(ref reentered) == 1)
            {
                Assert.True((await services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, ct)).IsSuccess);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Found, Encoding.UTF8, "application/json") };
        });

        var answered = await In(Reading(), () => services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, Ct)).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(350000, answered.Value!.Value);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_leader_cancelled_leaves_its_waiters_to_send_and_a_waiter_cancelled_ends_its_wait_alone()
    {
        var first = new TaskCompletionSource();
        _transport.Then(async (_, ct) =>
        {
            await first.Task.WaitAsync(ct);
            throw new InvalidOperationException("unreachable");
        }).Then(HttpStatusCode.OK, Found);
        var services = Services();
        using var leaderCancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var waiterCancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var leader = Task.Run(() => In(Reading(), () => services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, leaderCancel.Token)), Ct);
        while (_transport.Sent.IsEmpty)
        {
            await Task.Delay(5, Ct);
        }
        var cancelledWaiter = Task.Run(() => In(Reading(), () => services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, waiterCancel.Token)), Ct);
        var waiter = Task.Run(() => In(Reading(), () => services.GetRequiredService<Appraiser>().DetailAsync("1 Main St", null, Ct)), Ct);
        var fills = services.GetRequiredService<KeptFills>();
        while (fills.Waiting < 2)
        {
            await Task.Delay(5, Ct);
        }

        await waiterCancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);
        Assert.Equal(1, fills.Waiting);
        await leaderCancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);

        Assert.Equal(350000, (await waiter).Value!.Value);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_billed_hit_records_no_send_and_tells_the_one_it_saved()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();

        await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct));
        _ = Saved();
        var hitting = Reading();
        await In(hitting, () => appraiser.DetailAsync("1 Main St", null, Ct));

        var (send, _, _, _) = Assert.Single(_ledger.Started);
        var saved = Assert.Single(Saved());
        Assert.Equal((send.Id.ToString(), "appraiser", "detail"), (saved.Provider!.SavedFrom, saved.Provider.Name, saved.Provider.Action));
        // What an enclosing [Cached] read keeps with its result, and tells its own later hits.
        Assert.Equal([new SavedSend(send.Id, "appraiser", "detail")], hitting.BilledSends);
    }

    [Fact]
    public async Task Fresh_replaces_the_kept_answer()
    {
        _transport.Then(HttpStatusCode.OK, Found).Then(HttpStatusCode.OK, """{"address":"1 Main St","value":400000}""");
        var appraiser = Appraiser();

        await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct));
        var fresh = await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct, fresh: true));
        var after = await In(Reading(), () => appraiser.DetailAsync("1 Main St", null, Ct));

        Assert.Equal((400000m, 400000m), (fresh.Value!.Value, after.Value!.Value));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task Forget_by_row_drops_every_answer_under_it_and_by_request_drops_that_one()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        var row = Guid.NewGuid();
        async Task Ask(string address)
        {
            var reading = Reading();
            await In(reading, () => appraiser.DetailAsync(address, Key(reading, row), Ct));
        }

        await Ask("1 Main St");
        await Ask("2 Main St");
        var forgetting = Writing();
        Assert.True((await In(forgetting, () => appraiser.ForgetDetailAsync("1 Main St", Key(forgetting, row), Ct))).IsSuccess);
        await Ask("1 Main St");
        await Ask("2 Main St");
        Assert.Equal(3, _transport.Sent.Count);

        var dropping = Writing();
        Assert.True((await In(dropping, () => appraiser.ForgetRowAsync(Key(dropping, row, column: "ledger_key"), Ct))).IsSuccess);
        await Ask("1 Main St");
        await Ask("2 Main St");
        Assert.Equal(5, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_forget_is_refused_from_a_read()
    {
        var reading = Reading();

        await Assert.ThrowsAsync<InvalidOperationException>(() => In(reading, () => Appraiser().ForgetRowAsync(Key(reading, Guid.NewGuid()), Ct)));
    }

    /// <summary>
    /// A write that loaded a credential, then saw a forget and a new credential commit on its row, is neither answered what the
    /// new one keeps nor keeps its own answer under the new token: it asks the vendor itself.
    /// </summary>
    [Fact]
    public async Task A_write_whose_credential_was_replaced_and_forgotten_meanwhile_neither_hits_nor_keeps()
    {
        _transport.Then(HttpStatusCode.OK, """{"address":"1 Main St","value":2}""").Then(HttpStatusCode.OK, """{"address":"1 Main St","value":1}""");
        var appraiser = Appraiser();
        var row = Guid.NewGuid();
        var stale = Writing();
        var old = Key(stale, row, key: "old-account");
        var replacing = Writing();
        await In(replacing, () => appraiser.ForgetRowAsync(Key(replacing, row, key: "new-account"), Ct));
        var filling = Writing();
        var replacement = await In(filling, () => appraiser.DetailAsync("1 Main St", Key(filling, row, key: "new-account"), Ct));
        _tokens.Current = loaded => !ReferenceEquals(loaded, StaleSource(old));

        var answered = await In(stale, () => appraiser.DetailAsync("1 Main St", old, Ct));
        _tokens.Current = null;
        var next = Writing();
        var after = await In(next, () => appraiser.DetailAsync("1 Main St", Key(next, row, key: "new-account"), Ct));

        Assert.Equal((2m, 1m, 2m), (replacement.Value!.Value, answered.Value!.Value, after.Value!.Value));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_forget_after_a_fresh_in_the_same_operation_wins()
    {
        _transport.Then(HttpStatusCode.OK, Found).Then(HttpStatusCode.OK, """{"address":"1 Main St","value":1}""").Then(HttpStatusCode.OK, """{"address":"1 Main St","value":2}""");
        var appraiser = Appraiser();
        var writing = Writing();

        await In(writing, () => appraiser.DetailAsync("1 Main St", null, Ct));
        var fresh = await In(writing, () => appraiser.DetailAsync("1 Main St", null, Ct, fresh: true));
        await In(writing, () => appraiser.ForgetDetailAsync("1 Main St", null, Ct));
        var after = await In(writing, () => appraiser.DetailAsync("1 Main St", null, Ct));

        Assert.Equal((1m, 2m), (fresh.Value!.Value, after.Value!.Value));
        Assert.Equal(3, _transport.Sent.Count);
    }

    [Fact]
    public void A_records_shape_holds_an_unsigned_enums_every_value()
    {
        var shape = KeptRecords.Of(typeof(Graded), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() });

        Assert.NotEmpty(shape);
    }

    private static ISealed StaleSource(ProviderCredential credential) => credential.Source!;

    [Fact]
    public async Task An_answer_is_shared_across_scopes_only_with_the_opt_in_and_its_holder_stays_apart()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();

        await In(Reading("acme"), () => appraiser.SharedAsync("1 Main St", null, Ct));
        await In(Reading("globex"), () => appraiser.SharedAsync("1 Main St", null, Ct));
        await In(Reading("globex", holder: "team-1"), () => appraiser.SharedAsync("1 Main St", null, Ct));
        await In(Reading("acme"), () => appraiser.DetailAsync("1 Main St", null, Ct));
        await In(Reading("globex"), () => appraiser.DetailAsync("1 Main St", null, Ct));

        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_shared_population_is_forgotten_only_by_a_platform_operation()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Appraiser();
        await In(Reading("acme"), () => appraiser.SharedAsync("1 Main St", null, Ct));

        await In(Writing("globex"), () => appraiser.ForgetOwnAsync(Ct));
        await In(Reading("acme"), () => appraiser.SharedAsync("1 Main St", null, Ct));
        Assert.Single(_transport.Sent);

        await Assert.ThrowsAsync<InvalidOperationException>(() => In(Writing("globex"), () => appraiser.ForgetSharedAsync("1 Main St", Ct)));
        await In(Platform(), () => appraiser.ForgetOwnAsync(Ct));
        await In(Reading("acme"), () => appraiser.SharedAsync("1 Main St", null, Ct));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task Two_hosts_on_one_store_share_an_answer_holding_personal_data_and_the_store_shows_none_of_it()
    {
        _transport.Then(HttpStatusCode.OK, """{"address":"1 Main St","name":"Ada Lovelace"}""");
        var shared = new KeptStoreInMemory(_time);

        await In(Reading(), () => Appraiser(store: shared).OwnerAsync("1 Main St", Ct));
        var other = await In(Reading(), () => Appraiser(store: shared).OwnerAsync("1 Main St", Ct));

        Assert.Equal("Ada Lovelace", other.Value.Name);
        Assert.Single(_transport.Sent);
        var (key, value) = Assert.Single(shared.Entries);
        Assert.DoesNotContain("Ada", key, StringComparison.Ordinal);
        Assert.DoesNotContain("Main", key, StringComparison.Ordinal);
        Assert.DoesNotContain("acme", key, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada", Encoding.UTF8.GetString(Convert.FromBase64String(value)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_made_from_text_is_refused()
    {
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            In(Reading(), () => Appraiser().DetailAsync("1 Main St", ProviderCredential.Bearer("conn-1", "token"), Ct)));

        Assert.Contains("a credential made from text", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_read_that_captures_its_caller_and_a_stream_are_refused()
    {
        var appraiser = Appraiser();

        await Assert.ThrowsAsync<InvalidOperationException>(() => In(Reading(), () => appraiser.CapturingAsync("ada", Ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => In(Reading(), () => appraiser.StreamedAsync(Ct)));
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Outside_an_operations_handler_a_kept_action_is_sent_live_and_logged()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var appraiser = Services(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport, outside: true))).GetRequiredService<Appraiser>();

        await appraiser.SearchAsync(new Area("10001"), Ct);
        await appraiser.SearchAsync(new Area("10001"), Ct);

        Assert.Equal(2, _transport.Sent.Count);
        Assert.Contains(_logs.Written, w => w.Contains("appraiser search keeps its answer, and was sent outside an operation's handler", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stand_ins_answer_and_the_vendors_are_kept_apart()
    {
        _transport.Then(HttpStatusCode.OK, Found);
        var faked = Services(more: s => s.AddSingleton(new FakedWire("appraiser"))).GetRequiredService<Appraiser>();
        var live = Appraiser();

        await In(Reading(), () => faked.DetailAsync("1 Main St", null, Ct));
        await In(Reading(), () => live.DetailAsync("1 Main St", null, Ct));

        Assert.Equal(2, _transport.Sent.Count);
    }

    private sealed class FailingStore : IKeptStore
    {
        public ValueTask<string?> GetAsync(string key, CancellationToken ct) => ValueTask.FromResult<string?>(null);

        public ValueTask SetAsync(string key, string sealedAnswer, TimeSpan expiry, CancellationToken ct) => throw new InvalidOperationException("the store, unreachable");

        public ValueTask RemoveAsync(string key, CancellationToken ct) => throw new InvalidOperationException("the store, unreachable");
    }
}
