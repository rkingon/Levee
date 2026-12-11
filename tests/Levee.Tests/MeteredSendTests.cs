using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A part's rate, the same whoever asks: a billed vendor read, kept for every tenant.</summary>
[Operation("probe.rate", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record Rate(string Part) : IOperation<decimal>;

/// <summary>The same, sent with a tenant's credential.</summary>
[Operation("probe.rate_as_tenant", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record RateAsTenant(string Part) : IOperation<decimal>;

/// <summary>The same, read through a tenant's own kept read.</summary>
[Operation("probe.rate_through_tenant", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record RateThroughTenant(string Tenant, string Part) : IOperation<decimal>;

/// <summary>The same, authenticated by a header set by hand.</summary>
[Operation("probe.rate_headed", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record RateHeaded(string Header, string Part) : IOperation<decimal>;

/// <summary>The same, read from a tenant's stream.</summary>
[Operation("probe.rate_through_ticks", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record RateThroughTicks(string Tenant, string Part, TickedBy By) : IOperation<decimal>;

/// <summary>A tenant's stream of its price: read with its connection's credential, or from its own kept read.</summary>
[Operation("probe.tenant_ticks", "member")]
public sealed record TenantTicks(string Tenant, string Part, TickedBy By) : ISubscription<Tick>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public enum TickedBy
{
    TenantsCredential,
    TenantsKeptRead,
}

/// <summary>A tenant's price, read with its own connection's credential and kept for its caller.</summary>
[Operation("probe.tenant_price", "member")]
[Cached(Seconds = 60)]
public sealed record TenantPrice(string Tenant, string Part) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's lookup, kept by no one.</summary>
[Operation("probe.tenant_lookup", "member")]
public sealed record TenantLookup(string Tenant, string Part) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A stream whose one item is a vendor's lookup.</summary>
[Operation("probe.price_ticks", "member")]
public sealed record PriceTicks(string Tenant, string Part) : ISubscription<Tick>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The provider is resolved by hand: every other host composing the probes registers no vendor.
internal sealed class RateHandler(IServiceProvider services) : IOperationHandler<Rate, decimal>
{
    public async Task<Result<decimal>> HandleAsync(Rate operation, OperationContext context, CancellationToken ct) =>
        (await services.GetRequiredService<Vendor>().PriceAsync(operation.Part, ct)).Map(q => q.Price);
}

internal sealed class RateAsTenantHandler(IServiceProvider services) : IOperationHandler<RateAsTenant, decimal>
{
    public async Task<Result<decimal>> HandleAsync(RateAsTenant operation, OperationContext context, CancellationToken ct) =>
        (await services.GetRequiredService<Vendor>().PriceAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-token"), ct)).Map(q => q.Price);
}

internal sealed class RateThroughTenantHandler(Dispatcher dispatcher) : IOperationHandler<RateThroughTenant, decimal>
{
    public Task<Result<decimal>> HandleAsync(RateThroughTenant operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new TenantPrice(operation.Tenant, operation.Part), context.Principal, ct);
}

internal sealed class RateHeadedHandler(IServiceProvider services) : IOperationHandler<RateHeaded, decimal>
{
    public async Task<Result<decimal>> HandleAsync(RateHeaded operation, OperationContext context, CancellationToken ct) =>
        (await services.GetRequiredService<Vendor>().PriceHeadedAsync(operation.Header, "tenant-secret", ct)).Map(q => q.Price);
}

internal sealed class RateThroughTicksHandler(Dispatcher dispatcher) : IOperationHandler<RateThroughTicks, decimal>
{
    public async Task<Result<decimal>> HandleAsync(RateThroughTicks operation, OperationContext context, CancellationToken ct)
    {
        var opened = await dispatcher.SubscribeAsync(new TenantTicks(operation.Tenant, operation.Part, operation.By), context.Principal, ct);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }
        await foreach (var tick in opened.Value.WithCancellation(ct))
        {
            return tick.Number;
        }
        return 0m;
    }
}

internal sealed class TenantTicksHandler(IServiceProvider services, Dispatcher dispatcher) : ISubscriptionHandler<TenantTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(TenantTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var price = subscription.By == TickedBy.TenantsCredential
            ? (await services.GetRequiredService<Vendor>().PriceAsAsync(ProviderCredential.Bearer($"conn-{subscription.Tenant}", "tenant-token"), ct)).Map(q => q.Price)
            : await dispatcher.SendAsync(new TenantPrice(subscription.Tenant, subscription.Part), context.Principal, ct);
        yield return new Tick((int)price.Value);
    }
}

internal sealed class TenantPriceHandler(IServiceProvider services) : IOperationHandler<TenantPrice, decimal>
{
    public static int Runs;

    public async Task<Result<decimal>> HandleAsync(TenantPrice operation, OperationContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref Runs);
        return (await services.GetRequiredService<Vendor>().PriceAsAsync(ProviderCredential.Bearer($"conn-{operation.Tenant}", "tenant-token"), ct)).Map(q => q.Price);
    }
}

internal sealed class TenantLookupHandler(IServiceProvider services) : IOperationHandler<TenantLookup, decimal>
{
    public async Task<Result<decimal>> HandleAsync(TenantLookup operation, OperationContext context, CancellationToken ct) =>
        (await services.GetRequiredService<Vendor>().LookupAsync(operation.Part, ct)).Map(q => q.Price);
}

internal sealed class PriceTicksHandler(IServiceProvider services) : ISubscriptionHandler<PriceTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(PriceTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var quote = await services.GetRequiredService<Vendor>().LookupAsync(subscription.Part, ct);
        yield return new Tick((int)quote.Value.Price);
    }
}

/// <summary>
/// Every vendor's send is observed as a product event as each attempt ends, under the call whose handler made it as the
/// dispatcher saw it come in; a read kept across scopes keeps the billed sends it saved, and is sent with no tenant's credential.
/// </summary>
public sealed class MeteredSendTests : IDisposable
{
    private readonly Store _store = new();
    private readonly Transport _transport = new();
    private readonly KeptReads _kept = new();
    private readonly ObservedBuffer _buffer;
    private readonly Ledger _ledger;

    public MeteredSendTests()
    {
        _ledger = new Ledger(_transport);
        _buffer = new ObservedBuffer("test", 100, new DrainFilter().WithoutSubjects(SubjectKind.Operator).Takes);
    }

    public void Dispose() => _transport.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Member Ada = new("ada", "acme");

    private Dispatcher Build(Action<ProviderOptions>? options = null, bool drained = true) => Services(options, drained).GetRequiredService<Dispatcher>();

    private IServiceProvider Services(Action<ProviderOptions>? options = null, bool drained = true) => DispatcherTests.Services(_store, new Outcomes(), more: s =>
    {
        s.AddLogging();
        s.AddSingleton<IBilledSendLedger>(_ledger);
        s.AddSingleton<IReadCache>(_kept);
        if (drained)
        {
            s.AddSingleton(new ObservedEvents([_buffer], "9.9.9"));
        }
        s.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).ConfigurePrimaryHttpMessageHandler(() => _transport);
    });

    private List<ProductEvent> Sends()
    {
        var sends = new List<ProductEvent>();
        while (_buffer.Reader.TryRead(out var observed))
        {
            if (observed.Kind == "provider.attempt")
            {
                sends.Add(observed);
            }
        }
        return sends;
    }

    private static JsonElement Json(object input) => JsonSerializer.SerializeToElement(input, LeveeJson.Options);

    [Fact]
    public async Task An_attempt_is_an_event_of_its_provider_action_and_the_call_that_sent_it()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var looked = await Build().SendFromClientAsync(Entry.Http, "probe.tenant_lookup", Json(new TenantLookup("acme", "p")), Ada, Ct);

        Assert.True(looked.IsSuccess);
        var sent = Assert.Single(Sends());
        Assert.Equal(("vendor lookup", "probe.tenant_lookup", "acme", "ada", "user", "http", "ok", "observed"),
            (sent.Event, sent.Operation, sent.Scope, sent.Subject, sent.SubjectKind, sent.Entry, sent.Outcome, sent.Source));
        Assert.Equal(("vendor", "lookup", "2xx", 1, 200, null, null), (sent.Provider!.Name, sent.Provider.Action, sent.Provider.Outcome, sent.Provider.Attempt,
            sent.Provider.Status, sent.Provider.Connection, sent.Provider.Origin));
        Assert.NotNull(sent.Provider.Call);
        Assert.NotNull(sent.DurationMs);
        Assert.Equal("9.9.9", sent.AppVersion);
    }

    [Fact]
    public async Task Each_attempt_of_a_retried_call_is_its_own_event_under_one_call()
    {
        _transport.Then(HttpStatusCode.BadGateway).Throws(new HttpRequestException(HttpRequestError.ConnectionError))
            .Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var looked = await Build(o => o.Retries = 2).SendAsync(new TenantLookup("acme", "p"), Ada, Ct);

        Assert.True(looked.IsSuccess);
        var sends = Sends();
        Assert.Equal([(1, "5xx", "failed", null), (2, LeveeErrors.ProviderUnavailable, "failed", LeveeErrors.ProviderUnavailable), (3, "2xx", "ok", null)],
            sends.Select(s => (s.Provider!.Attempt, s.Provider.Outcome, s.Outcome, s.ErrorCode)));
        Assert.Single(sends.Select(s => s.Provider!.Call).Distinct());
    }

    [Fact]
    public async Task A_billed_send_is_metered_under_its_send_id()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Build().SendAsync(new Rate($"p{Guid.NewGuid():N}"), Ada, Ct);

        Assert.Equal(Assert.Single(_ledger.Started).Send.Id.ToString(), Assert.Single(Sends()).Provider!.Call);
    }

    /// <summary>Tenants asking a rate at once, before anyone has kept it, pay for one send between them: each is told the send it saved.</summary>
    [Fact]
    public async Task Concurrent_misses_of_a_read_kept_across_scopes_pay_for_one_send_and_each_waiter_is_told_it_saved_it()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _transport.Then(async (_, ct) =>
        {
            await answer.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"part_number":"p","price":2}""", System.Text.Encoding.UTF8, "application/json") };
        });
        var dispatcher = Build();
        var part = $"p{Guid.NewGuid():N}";
        var paid = dispatcher.SendAsync(new Rate(part), Ada, Ct);
        while (_transport.Sent.IsEmpty)
        {
            await Task.Delay(5, Ct);
        }

        var waiters = new[] { new Member("grace", "globex"), new Member("alan", "initech") }.Select(m => dispatcher.SendAsync(new Rate(part), m, Ct)).ToArray();
        while (dispatcher.Waiting < waiters.Length)
        {
            await Task.Delay(5, Ct);
        }
        answer.SetResult();
        var rates = await Task.WhenAll([paid, .. waiters]);

        Assert.All(rates, r => Assert.Equal(2m, r.Value));
        Assert.Single(_transport.Sent);
        var send = Assert.Single(_ledger.Started).Send;
        Assert.Equal([("ada", "2xx", null), ("alan", "saved", send.Id.ToString()), ("grace", "saved", send.Id.ToString())],
            Sends().Select(s => (s.Subject, s.Provider!.Outcome, s.Provider.SavedFrom)).OrderBy(s => s.Subject));
    }

    /// <summary>A long step's adapter sends a billed call as its process: recorded and metered under its caller and scope, by one id.</summary>
    [Fact]
    public async Task A_billed_send_from_a_long_step_is_recorded_and_metered_as_its_process_under_one_id()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var services = Services();
        var step = LongStep.Enter(new LongStep(Ada, new WorkScope("acme", ReadOnly: false), typeof(object), new object(), "price",
            new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, null), Ct) { Process = "Repricing" });
        Result<Quote> quote;
        try
        {
            quote = await services.GetRequiredService<Vendor>().PriceAsync("p", Ct);
        }
        finally
        {
            step.End();
        }

        Assert.True(quote.IsSuccess);
        var recorded = Assert.Single(_ledger.For)!;
        Assert.Equal(("Repricing", "ada", "acme", (object?)step), (recorded.Operation, recorded.Principal.Subject, recorded.Scope.Key, recorded.Step));
        var sent = Assert.Single(Sends());
        Assert.Equal((Assert.Single(_ledger.Started).Send.Id.ToString(), "Repricing", "acme", "ada", "process"),
            (sent.Provider!.Call, sent.Operation, sent.Scope, sent.Subject, sent.Entry));
        Assert.Equal(BilledOutcome.Answered, Assert.Single(_ledger.Ended).End.Outcome);
    }

    /// <summary>A job's run comes in as the job, established as its enqueuer was: what its sends are metered as.</summary>
    [Fact]
    public async Task A_jobs_send_is_metered_as_the_job_its_caller_established_as_its_enqueuer_was()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var run = new Member("ada", "acme");
        Dispatcher.Credit(run, CredentialKind.ApiKey);

        await Build().SendJsonAsync(Entry.Job, "probe.tenant_lookup", Json(new TenantLookup("acme", "p")), run, Ct);

        var sent = Assert.Single(Sends());
        Assert.Equal(("job", "api_key", "probe.tenant_lookup", "acme"), (sent.Entry, sent.Credential, sent.Operation, sent.Scope));
    }

    [Fact]
    public async Task A_streams_send_is_metered_as_the_stream_it_was_opened_as()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":3}""");

        var opened = await Build().SubscribeFromClientAsync(Entry.Http, "probe.price_ticks", Json(new PriceTicks("acme", "p")), Ada, Ct);
        await foreach (var _ in opened.Value)
        {
        }

        var sent = Assert.Single(Sends());
        Assert.Equal(("http", "probe.price_ticks", "acme", "ada"), (sent.Entry, sent.Operation, sent.Scope, sent.Subject));
    }

    [Fact]
    public async Task A_drain_that_leaves_operators_out_takes_none_of_their_sends()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var dispatcher = Build();
        var staff = new Member("grace", "acme");
        Dispatcher.RecordAs(staff, SubjectKind.Operator);

        await dispatcher.SendAsync(new TenantLookup("acme", "p"), staff, Ct);
        await dispatcher.SendAsync(new TenantLookup("acme", "p"), Ada, Ct);

        Assert.Equal(["ada"], Sends().Select(s => s.Subject));
    }

    [Fact]
    public async Task Nothing_is_built_where_nothing_drains_it()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var looked = await Build(drained: false).SendAsync(new TenantLookup("acme", "p"), Ada, Ct);

        Assert.True(looked.IsSuccess);
        Assert.False(_buffer.Reader.TryRead(out _));
    }

    /// <summary>A rate one tenant's call paid for answers another's from what was kept, which is told the send it saved.</summary>
    [Fact]
    public async Task A_read_kept_across_scopes_answers_every_tenant_and_tells_each_hit_the_send_it_saved()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var dispatcher = Build();
        var part = $"p{Guid.NewGuid():N}";

        var paid = await dispatcher.SendAsync(new Rate(part), Ada, Ct);
        await dispatcher.SendAsync(new Remember("acme", "milk", "1"), new Member("root", null, Admin: true), Ct);
        await dispatcher.SendAsync(new Reset(), new Member("root", null, Admin: true), Ct);
        var saved = await dispatcher.SendAsync(new Rate(part), new Member("grace", "globex"), Ct);

        Assert.Equal((2m, 2m), (paid.Value, saved.Value));
        Assert.Single(_transport.Sent);
        var send = Assert.Single(_ledger.Started).Send;
        var sends = Sends();
        Assert.Equal([("ada", "2xx", null), ("grace", "saved", send.Id.ToString())], sends.Select(s => (s.Subject, s.Provider!.Outcome, s.Provider.SavedFrom)));
        Assert.Equal(("probe.rate", "ok", "vendor price", null, null), (sends[1].Operation, sends[1].Outcome, sends[1].Event, sends[1].Provider!.Call, sends[1].DurationMs));
    }

    [Fact]
    public async Task A_send_with_a_tenants_credential_under_a_read_kept_across_scopes_is_refused_before_anything_is_sent()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var services = Services();
        var filling = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.rate")!, new WorkScope(null, ReadOnly: true) { Unscoped = true },
            DateTimeOffset.UnixEpoch) { FillsAcrossScopes = true };
        var child = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.tenant_price")!, new WorkScope("acme", ReadOnly: true), DateTimeOffset.UnixEpoch)
        {
            SentBy = filling,
        };

        var refused = await services.GetRequiredService<Dispatcher>().SendAsync(new RateAsTenant($"p{Guid.NewGuid():N}"), Ada, Ct);
        InvalidOperationException thrown;
        using (AmbientOperation.Enter(child))
        {
            thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                services.GetRequiredService<Vendor>().PriceAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-token"), Ct));
        }

        Assert.Equal(LeveeErrors.Internal, refused.Error!.Code);
        Assert.StartsWith("vendor price.as carries conn-acme's credential, not all of it sealed on a table only the platform writes and was sent under probe.rate, "
            + "a read kept AcrossScopes", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
        Assert.Empty(_ledger.Started);
        Assert.Empty(_kept.Sets);
    }

    /// <summary>A tenant's endpoint is a tenant's, whatever credential it's sent with: one the platform holds changes nothing.</summary>
    [Fact]
    public async Task A_send_to_a_tenants_endpoint_with_the_platforms_credential_under_a_read_kept_across_scopes_is_refused()
    {
        var services = Services();
        var filling = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.rate")!, new WorkScope(null, ReadOnly: true) { Unscoped = true },
            DateTimeOffset.UnixEpoch) { FillsAcrossScopes = true };
        var platform = (Sealed<PrintedKey>)((ISealed)Sealed<PrintedKey>.Read([1])).Bind([1], new SealedSlot("app", "public", "keys", "key", Guid.CreateVersion7()),
            filling.Unit, typeof(object), null, platform: true, withheld: false);

        InvalidOperationException thrown;
        using (AmbientOperation.Enter(filling))
        {
            thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                services.GetRequiredService<Vendor>().PriceAtAsync(TenantEndpoint.Read("https://tenant.test"), ProviderCredential.Bearer(platform, k => k.Key), Ct));
        }

        Assert.StartsWith("vendor price.at carries a tenant's endpoint and was sent under probe.rate", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>A header set by hand that authenticates is a credential the call chose: refused under a fill kept for everyone, and nothing kept.</summary>
    [Theory]
    [InlineData("Authorization")]
    [InlineData("Cookie")]
    public async Task A_send_authenticated_by_a_header_set_by_hand_under_a_read_kept_across_scopes_is_refused(string header)
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Build().SendAsync(new RateHeaded(header, $"p{Guid.NewGuid():N}"), Ada, Ct);

        Assert.Equal(LeveeErrors.Internal, refused.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Empty(_kept.Sets);
    }

    /// <summary>
    /// A stream carries no fill's ancestry into what it runs, so a fill kept for everyone opens none: not one reading with a
    /// tenant's credential, nor one answered from a tenant's prewarmed kept read.
    /// </summary>
    [Theory]
    [InlineData(TickedBy.TenantsCredential)]
    [InlineData(TickedBy.TenantsKeptRead)]
    public async Task A_stream_under_a_read_kept_across_scopes_is_refused_and_nothing_of_a_tenants_reaches_it(TickedBy by)
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var dispatcher = Build();
        var part = $"p{Guid.NewGuid():N}";
        var prewarmed = await dispatcher.SendAsync(new TenantPrice("acme", part), Ada, Ct);
        var runs = TenantPriceHandler.Runs;
        var (sent, kept) = (_transport.Sent.Count, _kept.Sets.Count);

        var through = await dispatcher.SendAsync(new RateThroughTicks("acme", part, by), Ada, Ct);

        Assert.Equal(2m, prewarmed.Value);
        Assert.Equal(LeveeErrors.Internal, through.Error!.Code);
        Assert.Equal(runs, TenantPriceHandler.Runs);
        Assert.Equal((sent, kept, 0), (_transport.Sent.Count, _kept.Sets.Count, _kept.Hits));
    }

    /// <summary>One opened elsewhere is refused as it's read under the fill, before anything of it runs.</summary>
    [Fact]
    public async Task A_stream_opened_elsewhere_is_refused_as_its_read_under_a_read_kept_across_scopes()
    {
        var services = Services();
        var opened = await services.GetRequiredService<Dispatcher>().SubscribeAsync(new TenantTicks("acme", "p", TickedBy.TenantsCredential), Ada, Ct);
        var filling = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.rate")!, new WorkScope(null, ReadOnly: true) { Unscoped = true },
            DateTimeOffset.UnixEpoch) { FillsAcrossScopes = true };

        OperationFailedException thrown;
        using (AmbientOperation.Enter(filling))
        {
            thrown = await Assert.ThrowsAsync<OperationFailedException>(async () =>
            {
                await foreach (var _ in opened.Value.WithCancellation(Ct))
                {
                }
            });
        }

        Assert.StartsWith("probe.tenant_ticks was read under probe.rate, a read kept AcrossScopes", thrown.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>A tenant's kept read answered under a fill kept for everyone would be every tenant's: it's run, and its tenant's credential refused.</summary>
    [Fact]
    public async Task A_kept_read_under_a_read_kept_across_scopes_is_neither_answered_nor_kept_from_the_cache()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var dispatcher = Build();
        var part = $"p{Guid.NewGuid():N}";
        var prewarmed = await dispatcher.SendAsync(new TenantPrice("acme", part), Ada, Ct);
        var runs = TenantPriceHandler.Runs;
        var (sent, kept) = (_transport.Sent.Count, _kept.Sets.Count);

        var through = await dispatcher.SendAsync(new RateThroughTenant("acme", part), Ada, Ct);

        Assert.Equal(2m, prewarmed.Value);
        Assert.Equal(LeveeErrors.Internal, through.Error!.Code);
        Assert.Equal(runs + 1, TenantPriceHandler.Runs);
        Assert.Equal((sent, kept), (_transport.Sent.Count, _kept.Sets.Count));
        Assert.Equal(0, _kept.Hits);
    }
}
