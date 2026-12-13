using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A read sent for one partition alone (<see cref="Dispatcher.SendScopedAsync"/>) holds everything it reaches there: what it
/// sends, a stream it opens or reads (opened before it or by it), what that stream's admissions send, and a send for a
/// partition of its own, which narrows the hold and never moves it. Nothing it sends is answered from a kept read, nor kept.
/// </summary>
public sealed class HeldReadTests
{
    private readonly Store _store = new();
    private readonly KeptReads _kept = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Member Root = new("root", null, Admin: true);

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, new Outcomes(), more: s =>
        {
            s.AddSingleton<IReadCache>(_kept);
            more?.Invoke(s);
        }).GetRequiredService<Dispatcher>();

    private static string Tag() => Guid.NewGuid().ToString("N");

    private static async Task<Result<int>> HeldAsync(Dispatcher dispatcher, IOperation<int> read, string within = "acme")
    {
        var held = await dispatcher.SendScopedAsync(read, Root, Ct, within);
        return held.IsSuccess ? held.Value.Value : held.Error;
    }

    private static void Refused(Result<int> result)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ScopeViolation), (result.Error.Kind, result.Error.Code));
    }

    [Fact]
    public async Task A_held_read_opens_a_stream_in_its_partition_and_is_refused_one_in_another_before_it_runs()
    {
        var dispatcher = Build();
        var (own, other) = (Tag(), Tag());

        var opened = await HeldAsync(dispatcher, new HeldOpens("acme", "acme", own));
        var elsewhere = await HeldAsync(dispatcher, new HeldOpens("acme", "globex", other));

        Assert.Equal(1, opened.Value);
        Assert.True(ConstantHandler.Read.ContainsKey(own));
        Refused(elsewhere);
        Assert.False(ConstantHandler.Read.ContainsKey(other));
    }

    [Fact]
    public async Task A_stream_opened_before_a_held_read_is_read_by_it_in_its_partition_alone()
    {
        var dispatcher = Build();
        var (own, other) = (Tag(), Tag());
        Opened.Streams[own] = (await dispatcher.SubscribeAsync(new Constant("acme"), Root, Ct)).Value;
        Opened.Streams[other] = (await dispatcher.SubscribeAsync(new Constant("globex"), Root, Ct)).Value;

        var read = await HeldAsync(dispatcher, new HeldPulls("acme", own));
        var elsewhere = await HeldAsync(dispatcher, new HeldPulls("acme", other));

        Assert.Equal(1, read.Value);
        Refused(elsewhere);
    }

    [Fact]
    public async Task A_stream_read_before_for_a_reader_held_to_nothing_isnt_read_on_by_a_held_one_and_one_a_held_reader_began_is()
    {
        var dispatcher = Build();
        var (unheld, held) = (Tag(), Tag());
        var stream = (await dispatcher.SubscribeAsync(new Constant("acme", Count: 3), Root, Ct)).Value;
        var begun = Opened.Handed[unheld] = stream.GetAsyncEnumerator(Ct);
        await begun.MoveNextAsync();
        Opened.Handed[held] = stream.GetAsyncEnumerator(Ct);

        var handedOn = await HeldAsync(dispatcher, new HeldPulls("acme", unheld, Handed: true));
        var first = await HeldAsync(dispatcher, new HeldPulls("acme", held, Handed: true));
        var again = await HeldAsync(dispatcher, new HeldPulls("acme", held, Handed: true));

        Refused(handedOn);
        Assert.Equal((1, 2), (first.Value, again.Value));
    }

    [Fact]
    public async Task A_refused_enumeration_closes_refused_alone_and_failed_where_its_cleanup_then_throws()
    {
        var buffer = new ObservedBuffer("test", 100);
        var dispatcher = Build(s => s.AddSingleton(new ObservedEvents([buffer], "9.9.9")));
        var (refused, cleanup) = (Tag(), Tag());
        var stream = (await dispatcher.SubscribeAsync(new Constant("acme", Count: 2), Root, Ct)).Value;
        var begun = Opened.Handed[refused] = stream.GetAsyncEnumerator(Ct);
        await begun.MoveNextAsync();
        var failing = Opened.Handed[cleanup] = (await dispatcher.SubscribeAsync(new CleanupFails(), Root, Ct)).Value
            .Select(t => t.Number).GetAsyncEnumerator(Ct);
        await failing.MoveNextAsync();

        Refused(await HeldAsync(dispatcher, new HeldPulls("acme", refused, Handed: true)));
        // Refused, its cleanup runs as it ends, and what that throws is what its reader is told.
        var failed = await HeldAsync(dispatcher, new HeldPulls("acme", cleanup, Handed: true));
        await foreach (var _ in stream.WithCancellation(Ct))
        {
        }

        var closed = new List<ProductEvent>();
        while (buffer.Reader.TryRead(out var each))
        {
            if (each.Kind == "subscription.close")
            {
                closed.Add(each);
            }
        }
        Assert.Equal(ErrorKind.Internal, failed.Error!.Kind);
        Assert.Equal([("failed", "internal"), ("ok", null), ("refused", LeveeErrors.ScopeViolation)],
            closed.Select(e => (e.Outcome, e.ErrorCode)).Order());
    }

    [Fact]
    public async Task A_streams_cleanup_run_as_a_held_reads_pull_is_refused_ends_it_is_held_to_that_partition()
    {
        var dispatcher = Build();
        var (tag, control) = (Tag(), Tag());
        var stream = (await dispatcher.SubscribeAsync(new CleansUp("acme", tag, "globex"), Root, Ct)).Value;
        var begun = Opened.Handed[tag] = stream.GetAsyncEnumerator(Ct);
        await begun.MoveNextAsync();
        var unheld = (await dispatcher.SubscribeAsync(new CleansUp("acme", control, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        await unheld.MoveNextAsync();

        Refused(await HeldAsync(dispatcher, new HeldPulls("acme", tag, Handed: true)));
        await unheld.DisposeAsync();

        Cleaned(tag, ran: false);
        Cleaned(control, ran: true);
    }

    [Fact]
    public async Task A_streams_cleanup_run_as_a_held_read_disposes_it_is_held_to_that_partition()
    {
        var dispatcher = Build();
        var tag = Tag();
        var begun = Opened.Handed[tag] = (await dispatcher.SubscribeAsync(new CleansUp("acme", tag, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        await begun.MoveNextAsync();

        var disposed = await HeldAsync(dispatcher, new HeldPulls("acme", tag, Handed: true, Dispose: true));

        Assert.Equal(1, disposed.Value);
        Cleaned(tag, ran: false);
    }

    [Fact]
    public async Task A_streams_cleanup_a_held_reads_fill_kept_across_scopes_disposes_is_held_to_its_partition()
    {
        var dispatcher = Build();
        var tag = Tag();
        var begun = Opened.Handed[tag] = (await dispatcher.SubscribeAsync(new CleansUp("acme", tag, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        await begun.MoveNextAsync();

        var disposed = await HeldAsync(dispatcher, new HeldPulls("acme", tag, Handed: true, Dispose: true, ByFill: true));

        Assert.Equal(1, disposed.Value);
        Cleaned(tag, ran: false);
    }

    [Fact]
    public async Task A_fill_kept_across_scopes_that_disposes_a_stream_its_services_read_a_tenant_in_as_they_end_keeps_nothing()
    {
        var dispatcher = Build(s => s.AddScoped<CleansUpAsDisposed>());
        var tag = Tag();
        Opened.Handed[tag] = (await dispatcher.SubscribeAsync(new CleansUpByItsServices("acme", tag, "acme"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        var pulled = await dispatcher.SendAsync(new HeldPulls("acme", tag, Handed: true), Root, Ct);
        var (hits, kept) = (_kept.Hits, _kept.Sets.Count);

        var disposed = await dispatcher.SendAsync(new DisposesAcrossScopes(tag), Root, Ct);
        var keptBy = _kept.Sets.Count;
        var again = await dispatcher.SendAsync(new DisposesAcrossScopes(tag), Root, Ct);

        Assert.Equal((1, 1, 1), (pulled.Value, disposed.Value, again.Value));
        Cleaned(tag, ran: true);
        Assert.Equal((kept, hits), (keptBy, _kept.Hits));
    }

    [Fact]
    public async Task A_streams_cleanup_an_unheld_read_disposes_keeps_the_hold_its_last_pull_was_under()
    {
        var dispatcher = Build();
        var tag = Tag();
        Opened.Handed[tag] = (await dispatcher.SubscribeAsync(new CleansUp("acme", tag, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);

        var pulled = await HeldAsync(dispatcher, new HeldPulls("acme", tag, Handed: true));
        var disposed = await dispatcher.SendAsync(new HeldPulls("acme", tag, Handed: true, Dispose: true), Root, Ct);

        Assert.Equal((1, 1), (pulled.Value, disposed.Value));
        Cleaned(tag, ran: false);
    }

    [Fact]
    public async Task A_streams_services_disposed_as_it_ends_are_held_as_its_handlers_cleanup_is()
    {
        var dispatcher = Build(s => s.AddScoped<CleansUpAsDisposed>());
        var tag = Tag();
        Opened.Handed[tag] = (await dispatcher.SubscribeAsync(new CleansUpByItsServices("acme", tag, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);

        var pulled = await HeldAsync(dispatcher, new HeldPulls("acme", tag, Handed: true));
        await Opened.Handed[tag].DisposeAsync();

        Assert.Equal(1, pulled.Value);
        Cleaned(tag, ran: false);
    }

    [Fact]
    public async Task A_streams_cleanup_ended_by_a_read_held_to_another_partition_than_its_last_pulls_reads_in_neither()
    {
        var dispatcher = Build();
        var (own, theirs) = (Tag(), Tag());
        Opened.Handed[own] = (await dispatcher.SubscribeAsync(new CleansUp("acme", own, "acme"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        Opened.Handed[theirs] = (await dispatcher.SubscribeAsync(new CleansUp("acme", theirs, "globex"), Root, Ct)).Value.GetAsyncEnumerator(Ct);

        var pulled = (await HeldAsync(dispatcher, new HeldPulls("acme", own, Handed: true)), await HeldAsync(dispatcher, new HeldPulls("acme", theirs, Handed: true)));
        var refused = (await HeldAsync(dispatcher, new HeldPulls("globex", own, Handed: true), within: "globex"),
            await HeldAsync(dispatcher, new HeldPulls("globex", theirs, Handed: true), within: "globex"));

        Assert.Equal((1, 1), (pulled.Item1.Value, pulled.Item2.Value));
        Refused(refused.Item1);
        Refused(refused.Item2);
        Cleaned(own, ran: false);
        Cleaned(theirs, ran: false);
    }

    [Fact]
    public async Task A_stream_pulled_in_a_cleanup_held_to_two_partitions_is_held_to_both_as_it_is_disposed_later()
    {
        var dispatcher = Build();
        var (inner, outer) = (Tag(), Tag());
        Opened.Handed[inner] = (await dispatcher.SubscribeAsync(new CleansUpUnscoped(inner, "acme"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        Opened.Handed[outer] = (await dispatcher.SubscribeAsync(new CleansUp("acme", outer, "acme", Pulls: inner), Root, Ct)).Value.GetAsyncEnumerator(Ct);

        var pulled = await HeldAsync(dispatcher, new HeldPulls("acme", outer, Handed: true));
        Refused(await HeldAsync(dispatcher, new HeldPulls("globex", outer, Handed: true), within: "globex"));
        var disposed = await HeldAsync(dispatcher, new HeldPulls("acme", inner, Handed: true, Dispose: true));

        Assert.Equal((1, 1), (pulled.Value, disposed.Value));
        Cleaned(outer, ran: false);
        Assert.Equal(1, CleansUpHandler.Cleaned[outer].Pulled!.Value.Value);
        Cleaned(inner, ran: false);
    }

    [Fact]
    public async Task A_stream_a_held_read_pulled_isnt_read_on_in_a_cleanup_held_to_two_partitions()
    {
        var dispatcher = Build();
        var (inner, outer) = (Tag(), Tag());
        Opened.Handed[inner] = (await dispatcher.SubscribeAsync(new CleansUpUnscoped(inner, "acme"), Root, Ct)).Value.GetAsyncEnumerator(Ct);
        Opened.Handed[outer] = (await dispatcher.SubscribeAsync(new CleansUp("acme", outer, "acme", Pulls: inner), Root, Ct)).Value.GetAsyncEnumerator(Ct);

        var first = await HeldAsync(dispatcher, new HeldPulls("acme", inner, Handed: true));
        var pulled = await HeldAsync(dispatcher, new HeldPulls("acme", outer, Handed: true));
        Refused(await HeldAsync(dispatcher, new HeldPulls("globex", outer, Handed: true), within: "globex"));

        Assert.Equal((1, 1), (first.Value, pulled.Value));
        Cleaned(outer, ran: false);
        Refused(CleansUpHandler.Cleaned[outer].Pulled!.Value);
    }

    /// <summary>What the stream's cleanup read: its partition's read run or refused as held, and no one's scope's read run either way.</summary>
    private static void Cleaned(string tag, bool ran)
    {
        var (then, unscoped, _) = CleansUpHandler.Cleaned[tag];
        Assert.True(unscoped);
        Assert.Equal(ran, CleanupReadHandler.Ran.ContainsKey(tag));
        if (ran)
        {
            Assert.True(then.IsSuccess);
        }
        else
        {
            Refused(then);
        }
    }

    [Fact]
    public async Task What_a_stream_a_held_read_opens_sends_as_it_admits_it_is_held_too()
    {
        var tag = Tag();
        var dispatcher = Build(s => s.AddScoped<IAdmission>(sp => new SendsElsewhereAsItAdmits(sp.GetRequiredService<Dispatcher>(), tag)));

        var unheld = await dispatcher.SendAsync(new HeldOpens("acme", "acme", tag), Root, Ct);
        var held = await HeldAsync(dispatcher, new HeldOpens("acme", "acme", tag));

        Assert.Equal(1, unheld.Value);
        Refused(held);
    }

    [Fact]
    public async Task A_send_for_a_partition_of_its_own_from_a_held_read_narrows_the_hold_and_never_moves_it()
    {
        var dispatcher = Build();
        var (own, other) = (Tag(), Tag());

        var narrowed = await HeldAsync(dispatcher, new HeldSends("acme", own, "acme", Within: "acme"));
        var moved = await HeldAsync(dispatcher, new HeldSends("acme", other, "globex", Within: "globex"));
        var unscoped = await HeldAsync(dispatcher, new HeldSends("acme", Tag(), Sent: ""));

        Assert.Equal(1, narrowed.Value);
        Refused(moved);
        Assert.Equal(1, unscoped.Value);
    }

    [Fact]
    public async Task A_held_read_sends_a_kept_read_that_runs_again_under_its_hold_and_keeps_nothing()
    {
        var dispatcher = Build();
        var tag = Tag();
        await dispatcher.SendAsync(new KeptOverview(tag, "acme", "acme:dept"), Root, Ct);
        var hit = await dispatcher.SendAsync(new KeptOverview(tag, "acme", "acme:dept"), Root, Ct);
        var kept = _kept.Sets.Count;

        var held = await HeldAsync(dispatcher, new HeldSends("acme", tag, "acme:dept"));

        Assert.Equal((1, 2), (hit.Value, held.Value));
        Assert.Equal(kept, _kept.Sets.Count);
    }

    [Fact]
    public async Task A_held_read_never_waits_on_a_fill_made_without_its_hold()
    {
        var dispatcher = Build();
        var (tag, gate) = Gate.New();
        var hits = _kept.Hits;
        var ada = new Key("ada", "acme");
        var leader = dispatcher.SendAsync(new GatedBoard(tag), ada, Ct);
        await Until(() => gate.Entered == 1);

        var held = dispatcher.SendScopedAsync(new GatedBoard(tag), ada, Ct, within: "acme");
        await Until(() => gate.Entered == 2);
        gate.Open();
        var (led, ran) = (await leader, await held);

        Assert.Equal([1, 2], new[] { led.Value.Run, ran.Value.Value.Run }.Order());
        Assert.Single(_kept.Sets);
        Assert.Equal(hits, _kept.Hits);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}

/// <summary>Sends another partition's tally as it admits a stream of <paramref name="tag"/>, refused where that send is.</summary>
internal sealed class SendsElsewhereAsItAdmits(Dispatcher dispatcher, string tag) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is not Constant { } constant || constant.Tag != tag)
        {
            return null;
        }
        var sent = await dispatcher.SendAsync(new KeptTally(tag, "globex"), context.Principal, ct);
        return sent.IsSuccess ? null : sent.Error;
    }
}

internal static class FirstItem
{
    public static async Task<Result<int>> OfAsync(IAsyncEnumerable<int> items, CancellationToken ct)
    {
        try
        {
            await foreach (var item in items.WithCancellation(ct))
            {
                return item;
            }
            return 0;
        }
        catch (OperationFailedException e)
        {
            return e.Error;
        }
    }
}

/// <summary>Opens a stream in <see cref="Streamed"/>, tagged, and answers its first item.</summary>
[Operation("probe.held_opens", "member")]
public sealed record HeldOpens(string Tenant, string Streamed, string Tag) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldOpensHandler(Dispatcher dispatcher) : IOperationHandler<HeldOpens, int>
{
    public async Task<Result<int>> HandleAsync(HeldOpens operation, OperationContext context, CancellationToken ct)
    {
        var opened = await dispatcher.SubscribeAsync(new Constant(operation.Streamed, operation.Tag), context.Principal, ct);
        return opened.IsSuccess ? await FirstItem.OfAsync(opened.Value, ct) : opened.Error;
    }
}

/// <summary>
/// Reads the stream a test opened under its tag, or reads on (or disposes, itself or by a read kept across scopes) an
/// enumeration a test began.
/// </summary>
[Operation("probe.held_pulls", "member")]
public sealed record HeldPulls(string Tenant, string Tag, bool Handed = false, bool Dispose = false, bool ByFill = false) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldPullsHandler(Dispatcher dispatcher) : IOperationHandler<HeldPulls, int>
{
    public async Task<Result<int>> HandleAsync(HeldPulls operation, OperationContext context, CancellationToken ct)
    {
        if (!operation.Handed)
        {
            return await FirstItem.OfAsync(Opened.Streams[operation.Tag], ct);
        }
        var handed = Opened.Handed[operation.Tag];
        if (operation.ByFill)
        {
            return await dispatcher.SendAsync(new DisposesAcrossScopes(operation.Tag), context.Principal, ct);
        }
        if (operation.Dispose)
        {
            await handed.DisposeAsync();
            return 1;
        }
        try
        {
            return await handed.MoveNextAsync() ? handed.Current : 0;
        }
        catch (OperationFailedException e)
        {
            return e.Error;
        }
    }
}

/// <summary>
/// Sends a tally of <see cref="Sent"/>'s for it alone where <see cref="Within"/> is given, an unscoped read where <see cref="Sent"/>
/// is empty, and otherwise its tenant's kept overview, which reads <see cref="Sent"/>'s tally.
/// </summary>
[Operation("probe.held_sends", "member")]
public sealed record HeldSends(string Tenant, string Tag, string Sent, string? Within = null) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class HeldSendsHandler(Dispatcher dispatcher) : IOperationHandler<HeldSends, int>
{
    public async Task<Result<int>> HandleAsync(HeldSends operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Sent.Length == 0)
        {
            var hello = await dispatcher.SendAsync(new Hello(), context.Principal, ct);
            return hello.IsSuccess ? 1 : hello.Error;
        }
        if (operation.Within is { } within)
        {
            var alone = await dispatcher.SendScopedAsync(new KeptTally(operation.Tag, operation.Sent), context.Principal, ct, within);
            return alone.IsSuccess ? alone.Value.Value : alone.Error;
        }
        return await dispatcher.SendAsync(new KeptOverview(operation.Tag, operation.Tenant, operation.Sent), context.Principal, ct);
    }
}

/// <summary>
/// A stream of two in its tenant whose cleanup, as it's disposed, reads <see cref="Then"/>'s partition and no one's scope, and
/// pulls the enumeration a test began under <see cref="Pulls"/>, keeping what each answered under its tag.
/// </summary>
[Operation("probe.cleans_up", "member")]
public sealed record CleansUp(string Tenant, string Tag, string Then, string? Pulls = null) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>As <see cref="CleansUp"/>, in no one's scope.</summary>
[Operation("probe.cleans_up_unscoped", "member", Unscoped = true)]
public sealed record CleansUpUnscoped(string Tag, string Then) : ISubscription<int>;

internal sealed class CleansUpHandler(Dispatcher dispatcher) : ISubscriptionHandler<CleansUp, int>, ISubscriptionHandler<CleansUpUnscoped, int>
{
    public static System.Collections.Concurrent.ConcurrentDictionary<string, (Result<int> Then, bool Unscoped, Result<int>? Pulled)> Cleaned { get; } =
        new(StringComparer.Ordinal);

    public IAsyncEnumerable<int> SubscribeAsync(CleansUp subscription, SubscriptionContext context, CancellationToken ct) =>
        Stream(context.Principal, subscription.Tag, subscription.Then, subscription.Pulls);

    public IAsyncEnumerable<int> SubscribeAsync(CleansUpUnscoped subscription, SubscriptionContext context, CancellationToken ct) =>
        Stream(context.Principal, subscription.Tag, subscription.Then, pulls: null);

    private async IAsyncEnumerable<int> Stream(Principal principal, string tag, string then, string? pulls)
    {
        try
        {
            yield return 1;
            yield return 2;
        }
        finally
        {
            var read = await dispatcher.SendAsync(new CleanupRead(tag, then), principal, CancellationToken.None);
            var unscoped = await dispatcher.SendAsync(new Hello(), principal, CancellationToken.None);
            Result<int>? pulled = null;
            if (pulls is not null)
            {
                var handed = Opened.Handed[pulls];
                try
                {
                    pulled = await handed.MoveNextAsync() ? handed.Current : 0;
                }
                catch (OperationFailedException e)
                {
                    pulled = e.Error;
                }
            }
            Cleaned[tag] = (read, unscoped.IsSuccess, pulled);
        }
    }
}

/// <summary>Disposes the enumeration a test began under its tag, as a read kept for every tenant.</summary>
[Operation("probe.disposes_across_scopes", "member", Unscoped = true)]
[Cached(Seconds = 60, Shared = true, AcrossScopes = true)]
public sealed record DisposesAcrossScopes(string Tag) : IOperation<int>;

internal sealed class DisposesAcrossScopesHandler : IOperationHandler<DisposesAcrossScopes, int>
{
    public async Task<Result<int>> HandleAsync(DisposesAcrossScopes operation, OperationContext context, CancellationToken ct)
    {
        await Opened.Handed[operation.Tag].DisposeAsync();
        return 1;
    }
}

/// <summary>As <see cref="CleansUp"/>, its cleanup a scoped service's, disposed with the stream's services.</summary>
[Operation("probe.cleans_up_by_its_services", "member")]
public sealed record CleansUpByItsServices(string Tenant, string Tag, string Then) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CleansUpByItsServicesHandler(IServiceProvider services) : ISubscriptionHandler<CleansUpByItsServices, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(CleansUpByItsServices subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        services.GetRequiredService<CleansUpAsDisposed>().Then = (context.Principal, subscription.Tag, subscription.Then);
        await Task.Yield();
        yield return 1;
        yield return 2;
    }
}

internal sealed class CleansUpAsDisposed(Dispatcher dispatcher) : IAsyncDisposable
{
    public (Principal Principal, string Tag, string Then)? Then { get; set; }

    public async ValueTask DisposeAsync()
    {
        if (Then is var (principal, tag, then))
        {
            var read = await dispatcher.SendAsync(new CleanupRead(tag, then), principal, CancellationToken.None);
            var unscoped = await dispatcher.SendAsync(new Hello(), principal, CancellationToken.None);
            CleansUpHandler.Cleaned[tag] = (read, unscoped.IsSuccess, null);
        }
    }
}

[Operation("probe.cleanup_read", "member")]
public sealed record CleanupRead(string Tag, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CleanupReadHandler : IOperationHandler<CleanupRead, int>
{
    /// <summary>The tags whose read ran.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, bool> Ran { get; } = new(StringComparer.Ordinal);

    public Task<Result<int>> HandleAsync(CleanupRead operation, OperationContext context, CancellationToken ct)
    {
        Ran[operation.Tag] = true;
        return Task.FromResult<Result<int>>(1);
    }
}
