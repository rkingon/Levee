using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// A [Cached] read's result is answered again until a write commits in its partition, held to its caller, its input, its
/// scope and the database it read, and only after the access policy and admissions allow the call.
/// </summary>
public sealed class CachedReadTests
{
    private readonly Store _store = new();
    private readonly Outcomes _outcomes = new();
    private readonly KeptReads _kept = new();

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, _outcomes, more: s =>
        {
            s.AddSingleton<IReadCache>(_kept);
            more?.Invoke(s);
        }).GetRequiredService<Dispatcher>();

    private static string Tag() => Guid.NewGuid().ToString("N");

    private static readonly Key Live = new("ada", "acme:live");

    [Fact]
    public async Task A_read_asked_again_is_answered_what_was_kept_without_its_handler()
    {
        var dispatcher = Build();
        var tag = Tag();

        var first = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var again = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal((1, 1), (first.Value.Run, again.Value.Run));
        var kept = Assert.Single(_kept.Sets);
        Assert.Equal((TimeSpan.FromSeconds(60), false), (kept.Expiry, kept.Local));
        Assert.DoesNotContain(tag, kept.Key, StringComparison.Ordinal);
        Assert.DoesNotContain("ada", kept.Key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_polls_read_under_its_claimed_consent_is_read_afresh_and_kept_for_no_one()
    {
        var dispatcher = Build();
        var tag = Tag();
        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Result<BoardView> polled;
        using (PolledConsent.Enter(new PolledConsent($"public.mail_lines/{Guid.CreateVersion7():D}", Guid.CreateVersion7(), new Dictionary<string, long> { ["mail"] = 2 })))
        {
            polled = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        }

        Assert.Equal(2, polled.Value.Run);
        Assert.Single(_kept.Sets);
    }

    [Fact]
    public async Task Another_caller_is_answered_their_own_unless_the_read_is_shared()
    {
        var dispatcher = Build();
        var tag = Tag();
        var grace = new Key("grace", "acme:live");

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var theirs = await dispatcher.SendAsync(new Board(tag), grace, CancellationToken.None);
        await dispatcher.SendAsync(new SharedBoard(tag), Live, CancellationToken.None);
        var shared = await dispatcher.SendAsync(new SharedBoard(tag), grace, CancellationToken.None);

        Assert.Equal((2, "grace"), (theirs.Value.Run, theirs.Value.Subject));
        Assert.Equal((1, "ada"), (shared.Value.Run, shared.Value.Subject));
    }

    [Fact]
    public async Task Another_input_or_scope_is_another_result()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var other = await dispatcher.SendAsync(new Board(tag + "x"), Live, CancellationToken.None);
        var globex = await dispatcher.SendAsync(new Board(tag), new Key("ada", "globex"), CancellationToken.None);

        Assert.Equal((1, 2), (other.Value.Run, globex.Value.Run));
    }

    [Fact]
    public async Task A_write_that_commits_in_the_partition_drops_every_subscopes_result()
    {
        var dispatcher = Build();
        var tag = Tag();
        var root = new Member("root", null, Admin: true);

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        await dispatcher.SendAsync(new Remember("globex", "elsewhere", "1"), root, CancellationToken.None);
        var kept = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        await dispatcher.SendAsync(new Remember("acme:test", "milk", "1"), root, CancellationToken.None);
        var after = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal((1, 2), (kept.Value.Run, after.Value.Run));
    }

    [Fact]
    public async Task A_platform_write_drops_every_partitions_result()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        await dispatcher.SendAsync(new Reset(), new Member("root", null, Admin: true), CancellationToken.None);
        var after = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(2, after.Value.Run);
    }

    [Fact]
    public async Task A_write_that_fails_drops_nothing()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var refused = await dispatcher.SendAsync(new Refuse(), new Member("root", null, Admin: true), CancellationToken.None);
        var after = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(("probe.refused", 1), (refused.Error!.Code, after.Value.Run));
    }

    [Fact]
    public async Task Another_database_is_another_result()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        _store.Target = "replica";
        var replica = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(2, replica.Value.Run);
    }

    [Fact]
    public async Task A_kept_result_is_answered_only_to_a_call_the_admissions_allow()
    {
        var tag = Tag();
        await Build().SendAsync(new Board(tag), Live, CancellationToken.None);

        var refused = await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal("admission.closed", refused.Error!.Code);
        Assert.Equal(0, _kept.Hits);
    }

    [Fact]
    public async Task A_result_holding_personal_data_is_kept_in_the_process_alone()
    {
        await Build().SendAsync(new KeptProfile(Tag()), Live, CancellationToken.None);

        Assert.True(Assert.Single(_kept.Sets).Local);
    }

    [Fact]
    public async Task A_kept_result_is_answered_as_the_wire_to_a_call_by_name()
    {
        var dispatcher = Build();
        var tag = Tag();
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new { tag });

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var json = await dispatcher.SendJsonAsync(Entry.App, "probe.board", input, Live, CancellationToken.None);

        Assert.Equal(1, json.Value.GetProperty("run").GetInt32());
    }

    [Fact]
    public async Task Nothing_is_kept_without_a_store()
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes).GetRequiredService<Dispatcher>();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var again = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(2, again.Value.Run);
    }

    [Fact]
    public async Task What_an_admission_reads_is_kept_under_the_generation_from_before_it()
    {
        var tag = Tag();
        var dispatcher = Build(s => s.AddScoped<IAdmission>(_ => new CommitsMeanwhile(_store, "acme")));

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var again = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(2, again.Value.Run);
    }

    [Fact]
    public async Task A_read_that_sends_one_beyond_its_partition_isnt_kept()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var (tag, near) = (Tag(), Tag());

        await dispatcher.SendAsync(new KeptOverview(tag, "acme", "globex"), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptOverview(tag, "acme", "globex"), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptOverview(near, "acme", "acme:test"), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptOverview(near, "acme", "acme:test"), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task A_read_whose_stream_sends_one_beyond_its_partition_isnt_kept()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var (tag, near) = (Tag(), Tag());

        await dispatcher.SendAsync(new KeptStreamedOverview(tag, "acme", "globex"), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptStreamedOverview(tag, "acme", "globex"), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptStreamedOverview(near, "acme", "acme:test"), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptStreamedOverview(near, "acme", "acme:test"), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task A_read_whose_stream_reads_a_stream_that_sends_one_beyond_its_partition_isnt_kept()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var (tag, near) = (Tag(), Tag());

        await dispatcher.SendAsync(new KeptStreamedOverview(tag, "acme", "globex", Nested: true), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptStreamedOverview(tag, "acme", "globex", Nested: true), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptStreamedOverview(near, "acme", "acme:test", Nested: true), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptStreamedOverview(near, "acme", "acme:test", Nested: true), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task A_read_that_opens_a_stream_beyond_its_partition_isnt_kept_though_it_reads_none_of_it()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var (tag, near) = (Tag(), Tag());

        await dispatcher.SendAsync(new KeptOpenedOverview(tag, "acme", "globex"), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptOpenedOverview(tag, "acme", "globex"), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptOpenedOverview(near, "acme", "acme:test"), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptOpenedOverview(near, "acme", "acme:test"), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task A_read_that_reads_a_stream_opened_beyond_its_partition_isnt_kept()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var (tag, near) = (Tag(), Tag());
        Opened.Streams[tag] = (await dispatcher.SubscribeAsync(new Constant("globex"), root, CancellationToken.None)).Value;
        Opened.Streams[near] = (await dispatcher.SubscribeAsync(new Constant("acme:test"), root, CancellationToken.None)).Value;

        await dispatcher.SendAsync(new KeptPulledOverview(tag, "acme"), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptPulledOverview(tag, "acme"), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptPulledOverview(near, "acme"), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptPulledOverview(near, "acme"), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task Each_read_of_one_opened_stream_is_part_of_its_own_readers_call()
    {
        var dispatcher = Build();
        var tag = Tag();
        var opened = (await dispatcher.SubscribeAsync(new Constant("acme", tag), new Member("root", null, Admin: true), CancellationToken.None)).Value;

        await foreach (var _ in opened)
        {
            break;
        }
        await foreach (var _ in opened)
        {
            break;
        }

        Assert.Equal(2, ConstantHandler.Read[tag].Distinct().Count());
    }

    [Fact]
    public async Task A_read_handed_a_stream_another_reader_pulled_isnt_kept()
    {
        var dispatcher = Build();
        var root = new Member("root", null, Admin: true);
        var tag = Tag();
        var opened = (await dispatcher.SubscribeAsync(new Constant("acme", Count: 2), root, CancellationToken.None)).Value;
        var handed = opened.GetAsyncEnumerator(CancellationToken.None);
        await handed.MoveNextAsync();
        Opened.Handed[tag] = handed;

        await dispatcher.SendAsync(new KeptPulledOverview(tag, "acme", Handed: true), root, CancellationToken.None);
        var again = await dispatcher.SendAsync(new KeptPulledOverview(tag, "acme", Handed: true), root, CancellationToken.None);
        await handed.DisposeAsync();

        Assert.Equal(2, again.Value);
    }

    [Fact]
    public async Task What_a_stream_its_handler_opens_is_authorized_by_is_part_of_the_read()
    {
        var (tag, near) = (Tag(), Tag());
        var dispatcher = Build(s => s.AddSingleton<IAccessPolicy>(sp => new ReadsElsewhereAsItAuthorizes(sp, tag)));
        var root = new Member("root", null, Admin: true);

        await dispatcher.SendAsync(new KeptOpenedOverview(tag, "acme", "acme"), root, CancellationToken.None);
        var beyond = await dispatcher.SendAsync(new KeptOpenedOverview(tag, "acme", "acme"), root, CancellationToken.None);
        await dispatcher.SendAsync(new KeptOpenedOverview(near, "acme", "acme"), root, CancellationToken.None);
        var within = await dispatcher.SendAsync(new KeptOpenedOverview(near, "acme", "acme"), root, CancellationToken.None);

        Assert.Equal((2, 1), (beyond.Value, within.Value));
    }

    [Fact]
    public async Task What_an_outcome_recorder_sends_is_no_part_of_the_read_whose_admission_it_followed()
    {
        var tag = Tag();
        var recorder = new ReadsElsewhereOnOutcome(tag);
        var dispatcher = Build(s => s
            .AddScoped<IAdmission>(sp => new SendsTallyAsItAdmits(sp.GetRequiredService<Dispatcher>(), tag))
            .AddSingleton<IOperationOutcome>(sp =>
            {
                recorder.Dispatcher = sp.GetRequiredService<Dispatcher>();
                return recorder;
            }));
        var root = new Member("root", null, Admin: true);

        await dispatcher.SendAsync(new KeptTally(tag, "acme"), root, CancellationToken.None);
        var again = await dispatcher.SendAsync(new KeptTally(tag, "acme"), root, CancellationToken.None);

        Assert.True(recorder.Sent);
        Assert.Equal(1, again.Value);
    }

    [Fact]
    public async Task Two_callers_of_one_subject_are_answered_their_own()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new KeptTally(tag, "acme"), new Member("ada", "acme"), CancellationToken.None);
        var admin = await dispatcher.SendAsync(new KeptTally(tag, "acme"), new Member("ada", "acme", Admin: true), CancellationToken.None);

        Assert.Equal(2, admin.Value);
    }

    [Fact]
    public async Task A_delivery_held_to_a_partition_and_one_held_to_its_key_are_answered_their_own()
    {
        var dispatcher = Build();
        var tag = Tag();
        var (whole, exact) = (new Key("connection/acme", "acme"), new Key("connection/acme", "acme"));
        Dispatcher.BindToDelivery(whole, InboundBinding.InPartition("ns", "acme"));
        Dispatcher.BindToDelivery(exact, InboundBinding.InScope("ns", "acme"));

        await dispatcher.SendAsync(new Board(tag), whole, CancellationToken.None);
        var held = await dispatcher.SendAsync(new Board(tag), exact, CancellationToken.None);

        Assert.Equal(2, held.Value.Run);
    }

    [Fact]
    public async Task A_shared_read_another_caller_filled_isnt_answered_to_a_delivery_its_binding_holds()
    {
        var dispatcher = Build();
        var tag = Tag();
        var bound = new Key("connection/acme", "acme");
        Dispatcher.BindToDelivery(bound, InboundBinding.InPartition("ns", "acme"));

        await dispatcher.SendAsync(new SharedBoard(tag), new Key("ada", "acme"), CancellationToken.None);
        var held = await dispatcher.SendAsync(new SharedBoard(tag), bound, CancellationToken.None);

        Assert.Equal(2, held.Value.Run);
    }

    [Theory]
    [InlineData(Effects.Write, false, 60, "it writes")]
    [InlineData(Effects.Read, true, 60, "it reads every scope's rows")]
    [InlineData(Effects.Read, false, 0, "it keeps its result 0 seconds")]
    [InlineData(Effects.Read, false, 86401, "it keeps its result 86401 seconds")]
    public void The_catalog_refuses_a_cached_operation_that_isnt_a_scopes_read(Effects effects, bool platform, int seconds, string why)
    {
        var descriptor = OperationDescriptor.Create<Board, BoardView>("probe.wrong", "", "member", effects,
            effects == Effects.Read ? Idempotency.Safe : Idempotency.Idempotent, platform, metadata: [new CachedAttribute { Seconds = seconds }]);

        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([descriptor]));

        Assert.StartsWith($"probe.wrong is [Cached], but {why}", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, "it's a scope's read")]
    [InlineData(true, false, "it's each caller's own")]
    [InlineData(false, false, "it's a scope's read and each caller's own")]
    public void The_catalog_refuses_a_read_kept_across_scopes_that_isnt_unscoped_and_shared(bool unscoped, bool shared, string why)
    {
        var descriptor = new OperationDescriptor<Board, BoardView>("probe.wrong", "", "member", Effects.Read, Idempotency.Safe, platform: false, @internal: false,
            metadata: [new CachedAttribute { Seconds = 60, Shared = shared, AcrossScopes = true }], errors: [], callerScoped: !unscoped, unscoped: unscoped,
            resultNullable: false, ScopeLevel.Partition);

        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([descriptor]));

        Assert.StartsWith($"probe.wrong is [Cached], but it's kept AcrossScopes, one result for every caller in every scope, and {why}. Fix: remove AcrossScopes",
            refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A key holds the format its value is written in, and a value that isn't this one's shape is read as a miss.</summary>
    [Fact]
    public async Task A_kept_value_of_another_shape_is_a_miss()
    {
        var dispatcher = Build();
        var tag = Tag();
        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);
        var (key, _, _) = Assert.Single(_kept.Sets);
        await _kept.SetAsync(key, $$"""{"tag":"{{tag}}","run":1,"subject":"ada"}""", TimeSpan.FromSeconds(60), local: false, CancellationToken.None);

        var again = await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        Assert.Equal(2, again.Value.Run);
    }

    [Fact]
    public async Task A_result_is_kept_with_the_sends_its_fill_billed()
    {
        var dispatcher = Build();
        var tag = Tag();

        await dispatcher.SendAsync(new Board(tag), Live, CancellationToken.None);

        var kept = JsonDocument.Parse(await _kept.GetAsync(Assert.Single(_kept.Sets).Key, CancellationToken.None) ?? "").RootElement;
        Assert.Equal((tag, 0), (kept.GetProperty("result").GetProperty("tag").GetString(), kept.GetProperty("saved").GetArrayLength()));
    }
}

internal sealed class KeptReads : IReadCache
{
    private readonly ConcurrentDictionary<string, string> _kept = new(StringComparer.Ordinal);

    public ConcurrentQueue<(string Key, TimeSpan Expiry, bool Local)> Sets { get; } = new();

    public int Hits;

    /// <summary>Every lookup answered nothing, as the store's client answers one it couldn't reach; what's set is still kept.</summary>
    public bool Unreachable { get; set; }

    public ValueTask<string?> GetAsync(string key, CancellationToken ct)
    {
        if (!Unreachable && _kept.TryGetValue(key, out var kept))
        {
            Interlocked.Increment(ref Hits);
            return ValueTask.FromResult<string?>(kept);
        }
        return ValueTask.FromResult<string?>(null);
    }

    /// <summary>Held before each value is kept, where a test holds it.</summary>
    public TaskCompletionSource? Keeping { get; set; }

    /// <summary>Every value set refused, as a store that can't be reached throws.</summary>
    public bool Refusing { get; set; }

    public async ValueTask SetAsync(string key, string result, TimeSpan expiry, bool local, CancellationToken ct)
    {
        if (Keeping is { } keeping)
        {
            await keeping.Task;
        }
        if (Refusing)
        {
            throw new InvalidOperationException("the read cache, unreachable");
        }
        _kept[key] = result;
        Sets.Enqueue((key, expiry, local));
    }
}

/// <summary>A write that commits in <paramref name="partition"/> while the call's admissions run, after its generation was read.</summary>
internal sealed class CommitsMeanwhile(Store store, string partition) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        lock (store)
        {
            if (!store.Generations.ContainsKey($"admitted:{partition}"))
            {
                store.Generations[$"admitted:{partition}"] = 1;
                store.Generations[partition] = store.Generations.GetValueOrDefault(partition) + 1;
            }
        }
        return Task.FromResult<Error?>(null);
    }
}

internal static class Runs
{
    private static readonly ConcurrentDictionary<string, int> Counted = new(StringComparer.Ordinal);

    public static int Next(string tag) => Counted.AddOrUpdate(tag, 1, (_, n) => n + 1);
}

public sealed record BoardView(string Tag, int Run, string Subject);

[Operation("probe.board", "member", CallerScoped = true)]
[Cached(Seconds = 60)]
public sealed record Board(string Tag) : IOperation<BoardView>;

[Operation("probe.shared_board", "member", CallerScoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record SharedBoard(string Tag) : IOperation<BoardView>;

public sealed record KeptProfileView(string Tag, [property: Personal] string Email);

[Operation("probe.kept_profile", "member", CallerScoped = true)]
[Cached(Seconds = 30)]
public sealed record KeptProfile(string Tag) : IOperation<KeptProfileView>;

internal sealed class BoardHandler : IOperationHandler<Board, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(Board operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView(operation.Tag, Runs.Next($"board:{operation.Tag}"), context.Principal.Subject));
}

internal sealed class SharedBoardHandler : IOperationHandler<SharedBoard, BoardView>
{
    // The first caller's subject, kept: what a shared read mustn't answer, which LEVEE041 refuses in an app's handler.
    public Task<Result<BoardView>> HandleAsync(SharedBoard operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView(operation.Tag, Runs.Next($"shared:{operation.Tag}"), context.Principal.Subject));
}

internal sealed class KeptProfileHandler : IOperationHandler<KeptProfile, KeptProfileView>
{
    public Task<Result<KeptProfileView>> HandleAsync(KeptProfile operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<KeptProfileView>>(new KeptProfileView(operation.Tag, "ada@example.com"));
}

[Operation("probe.kept_tally", "member")]
[Cached(Seconds = 60)]
public sealed record KeptTally(string Tag, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.kept_overview", "member")]
[Cached(Seconds = 60)]
public sealed record KeptOverview(string Tag, string Tenant, string Other) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class KeptTallyHandler : IOperationHandler<KeptTally, int>
{
    public Task<Result<int>> HandleAsync(KeptTally operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(Runs.Next($"tally:{operation.Tag}"));
}

internal sealed class KeptOverviewHandler(Dispatcher dispatcher) : IOperationHandler<KeptOverview, int>
{
    public async Task<Result<int>> HandleAsync(KeptOverview operation, OperationContext context, CancellationToken ct)
    {
        await dispatcher.SendAsync(new KeptTally(operation.Tag, operation.Other), context.Principal, ct);
        return Runs.Next($"overview:{operation.Tag}");
    }
}

[Operation("probe.kept_streamed_overview", "member")]
[Cached(Seconds = 60)]
public sealed record KeptStreamedOverview(string Tag, string Tenant, string Other, bool Nested = false) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.kept_opened_overview", "member")]
[Cached(Seconds = 60)]
public sealed record KeptOpenedOverview(string Tag, string Tenant, string Streamed) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A stream in its tenant that reads <see cref="OtherTallies"/>.</summary>
[Operation("probe.tallies_read", "member")]
public sealed record TalliesRead(string Tag, string Tenant, string Other) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TalliesReadHandler(Dispatcher dispatcher) : ISubscriptionHandler<TalliesRead, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(TalliesRead subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var tallies = await dispatcher.SubscribeAsync(new OtherTallies(subscription.Tag, subscription.Tenant, subscription.Other), context.Principal, ct);
        await foreach (var tally in tallies.Value.WithCancellation(ct))
        {
            yield return tally;
        }
    }
}

internal sealed class KeptOpenedOverviewHandler(Dispatcher dispatcher) : IOperationHandler<KeptOpenedOverview, int>
{
    public async Task<Result<int>> HandleAsync(KeptOpenedOverview operation, OperationContext context, CancellationToken ct)
    {
        _ = await dispatcher.SubscribeAsync(new OtherTallies(operation.Tag, operation.Streamed, operation.Streamed), context.Principal, ct);
        return Runs.Next($"opened:{operation.Tag}");
    }
}

/// <summary>A stream in its tenant whose handler sends a tally of <see cref="Other"/>'s.</summary>
[Operation("probe.other_tallies", "member")]
public sealed record OtherTallies(string Tag, string Tenant, string Other) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class OtherTalliesHandler(Dispatcher dispatcher) : ISubscriptionHandler<OtherTallies, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(OtherTallies subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return (await dispatcher.SendAsync(new KeptTally(subscription.Tag, subscription.Other), context.Principal, ct)).Value;
    }
}

internal sealed class KeptStreamedOverviewHandler(Dispatcher dispatcher) : IOperationHandler<KeptStreamedOverview, int>
{
    public async Task<Result<int>> HandleAsync(KeptStreamedOverview operation, OperationContext context, CancellationToken ct)
    {
        var tallies = operation.Nested
            ? await dispatcher.SubscribeAsync(new TalliesRead(operation.Tag, operation.Tenant, operation.Other), context.Principal, ct)
            : await dispatcher.SubscribeAsync(new OtherTallies(operation.Tag, operation.Tenant, operation.Other), context.Principal, ct);
        await foreach (var _ in tallies.Value.WithCancellation(ct))
        {
            break;
        }
        return Runs.Next($"streamed:{operation.Tag}");
    }
}

/// <summary>A stream of <see cref="Count"/> items in its tenant, which sends nothing.</summary>
[Operation("probe.constant", "member")]
public sealed record Constant(string Tenant, string? Tag = null, int Count = 1) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConstantHandler : ISubscriptionHandler<Constant, int>
{
    /// <summary>The context each enumeration of a tagged stream was handed.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentBag<SubscriptionContext>> Read { get; } =
        new(StringComparer.Ordinal);

    public async IAsyncEnumerable<int> SubscribeAsync(Constant subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (subscription.Tag is { } tag)
        {
            Read.GetOrAdd(tag, _ => []).Add(context);
        }
        for (var i = 1; i <= subscription.Count; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

/// <summary>Streams a test opened, by tag, for a handler to read.</summary>
internal static class Opened
{
    public static System.Collections.Concurrent.ConcurrentDictionary<string, IAsyncEnumerable<int>> Streams { get; } = new(StringComparer.Ordinal);

    /// <summary>Enumerations a test began, to be read on by a handler.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, IAsyncEnumerator<int>> Handed { get; } = new(StringComparer.Ordinal);
}

/// <summary>Reads the stream a test opened under its tag, wherever that is, or reads on an enumeration a test began.</summary>
[Operation("probe.kept_pulled_overview", "member")]
[Cached(Seconds = 60)]
public sealed record KeptPulledOverview(string Tag, string Tenant, bool Handed = false) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class KeptPulledOverviewHandler : IOperationHandler<KeptPulledOverview, int>
{
    public async Task<Result<int>> HandleAsync(KeptPulledOverview operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Handed)
        {
            await Opened.Handed[operation.Tag].MoveNextAsync();
            return Runs.Next($"pulled:{operation.Tag}");
        }
        await foreach (var _ in Opened.Streams[operation.Tag].WithCancellation(ct))
        {
            break;
        }
        return Runs.Next($"pulled:{operation.Tag}");
    }
}

/// <summary>Reads another partition's tally as it authorizes a stream of <paramref name="tag"/>, then grants as the tests' policy does.</summary>
internal sealed class ReadsElsewhereAsItAuthorizes(IServiceProvider services, string tag) : IAccessPolicy
{
    private readonly TestAccess _access = new();

    public async ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        if (request.Operation.Name == "probe.other_tallies" && request.Input is OtherTallies { } tallies && tallies.Tag == tag)
        {
            await services.GetRequiredService<Dispatcher>().SendAsync(new KeptTally(tag, "globex"), request.Principal, ct);
        }
        return await _access.AuthorizeAsync(request, ct);
    }
}

/// <summary>Sends a tally of its own as it admits <paramref name="tag"/>'s.</summary>
internal sealed class SendsTallyAsItAdmits(Dispatcher dispatcher, string tag) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is KeptTally { } tally && tally.Tag == tag)
        {
            await dispatcher.SendAsync(new KeptTally($"{tag}:child", "acme"), context.Principal, ct);
        }
        return null;
    }
}

/// <summary>As the admitted tally's own is told, reads another partition's, once: work detached from the call that told it.</summary>
internal sealed class ReadsElsewhereOnOutcome(string tag) : IOperationOutcome
{
    private int _sent;

    public Dispatcher? Dispatcher { get; set; }

    public bool Sent => Volatile.Read(ref _sent) == 1;

    public async Task RecordAsync(OperationOutcome outcome, CancellationToken ct)
    {
        if (outcome.Input.Contains($"{tag}:child", StringComparison.Ordinal) && Interlocked.Exchange(ref _sent, 1) == 0)
        {
            await Dispatcher!.SendAsync(new KeptTally($"{tag}:far", "globex"), new Member("root", null, Admin: true), ct);
        }
    }
}
