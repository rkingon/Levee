using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>An event of the app's own, as a read tracks it.</summary>
[ProductEvent("Echo Heard")]
public sealed record EchoHeard(string Said, [property: Personal] string By, [property: Secret] string Token);

/// <summary>An event of the app's own whose list's items take no null.</summary>
[ProductEvent("Words Heard")]
public sealed record WordsHeard(IReadOnlyList<string> Words);

[Operation("probe.words_heard", "member", Platform = true)]
public sealed record HeardWords(IReadOnlyList<string?> Words) : IOperation<Unit>;

internal sealed class HeardWordsHandler : IOperationHandler<HeardWords, Unit>
{
    public Task<Result<Unit>> HandleAsync(HeardWords operation, OperationContext context, CancellationToken ct)
    {
        context.Track(new WordsHeard(operation.Words!));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[Operation("probe.heard", "member", Platform = true)]
public sealed record Heard(string Text) : IOperation<EchoView>;

internal sealed class HeardHandler : IOperationHandler<Heard, EchoView>
{
    public Task<Result<EchoView>> HandleAsync(Heard operation, OperationContext context, CancellationToken ct)
    {
        context.Track(new EchoHeard(operation.Text, "Ada Lovelace", "t0k3n"));
        return Task.FromResult<Result<EchoView>>(new EchoView(operation.Text));
    }
}

[ProductEvent(Ignore = true)]
[Operation("probe.polled", "member", Platform = true)]
public sealed record Polled : IOperation<Unit>;

internal sealed class PolledHandler : IOperationHandler<Polled, Unit>
{
    public Task<Result<Unit>> HandleAsync(Polled operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A lookup the platform sends itself on every request (a credential checked): no step of a caller's.</summary>
[Operation("probe.lookup", "member", Platform = true, Internal = true)]
public sealed record Lookup : IOperation<Unit>;

internal sealed class LookupHandler : IOperationHandler<Lookup, Unit>
{
    public Task<Result<Unit>> HandleAsync(Lookup operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>An internal read whose handler tracks a fact: no event of its own, the fact still sent.</summary>
[Operation("probe.lookup_tracks", "member", Platform = true, Internal = true)]
public sealed record TrackingLookup(string Text) : IOperation<Unit>;

internal sealed class TrackingLookupHandler : IOperationHandler<TrackingLookup, Unit>
{
    public Task<Result<Unit>> HandleAsync(TrackingLookup operation, OperationContext context, CancellationToken ct)
    {
        context.Track(new EchoHeard(operation.Text, "Ada Lovelace", "t0k3n"));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

[ProductEvent]
[Operation("probe.lookup_counted", "member", Platform = true, Internal = true)]
public sealed record CountedLookup : IOperation<Unit>;

internal sealed class CountedLookupHandler : IOperationHandler<CountedLookup, Unit>
{
    public Task<Result<Unit>> HandleAsync(CountedLookup operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A read whose answer can be enumerated once: what a caller gets is what's kept of it, not what was left.</summary>
[Operation("probe.read_once", "member", Platform = true)]
public sealed record ReadOnce : IOperation<IEnumerable<int>>;

internal sealed class ReadOnceHandler : IOperationHandler<ReadOnce, IEnumerable<int>>
{
    public Task<Result<IEnumerable<int>>> HandleAsync(ReadOnce operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IEnumerable<int>>.Success(new Once([1, 2])));
}

/// <summary>A stream whose handler's cleanup throws as it's disposed.</summary>
[Operation("probe.cleanup_fails", "member", Platform = true)]
public sealed record CleanupFails : ISubscription<Tick>;

internal sealed class CleanupFailsHandler : ISubscriptionHandler<CleanupFails, Tick>
{
    public IAsyncEnumerable<Tick> SubscribeAsync(CleanupFails subscription, SubscriptionContext context, CancellationToken ct) => new Failing();

    private sealed class Failing : IAsyncEnumerable<Tick>, IAsyncEnumerator<Tick>
    {
        private bool _given;

        public Tick Current => new(1);

        public IAsyncEnumerator<Tick> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;

        public ValueTask<bool> MoveNextAsync()
        {
            var more = !_given;
            _given = true;
            return ValueTask.FromResult(more);
        }

        public ValueTask DisposeAsync() => ValueTask.FromException(new InvalidOperationException("the stream's cleanup failed"));
    }
}

public sealed class EventObservationTests
{
    private static readonly Member Ada = new("ada", "acme");
    private readonly Store _store = new();
    private readonly ObservedBuffer _buffer = new("test", 100);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build() =>
        DispatcherTests.Services(_store, new Outcomes(), more: s => s.AddSingleton(new ObservedEvents([_buffer], "9.9.9"))).GetRequiredService<Dispatcher>();

    private List<ProductEvent> Observed()
    {
        var seen = new List<ProductEvent>();
        while (_buffer.Reader.TryRead(out var each))
        {
            seen.Add(each);
        }
        return seen;
    }

    [Fact]
    public async Task A_read_is_observed_with_its_result_and_what_it_tracked_redacted()
    {
        await Build().SendAsync(new Heard("hi"), Ada, Ct);

        var observed = Observed();
        var call = Assert.Single(observed, e => e.Kind == "operation");
        Assert.Equal(("observed", "probe.heard", "ok", "app", "user", "9.9.9"), (call.Source, call.Event, call.Outcome, call.Entry, call.SubjectKind, call.AppVersion));
        Assert.True(call.Is<Heard>());
        Assert.Equal("hi", call.Result!.Value.GetProperty("said").GetString());
        Assert.NotNull(call.DurationMs);
        var heard = Assert.Single(observed, e => e.Kind == "custom");
        Assert.Equal("Echo Heard", heard.Event);
        Assert.True(heard.Is<EchoHeard>());
        Assert.Equal("[personal]", heard.Properties!.Value.GetProperty("by").GetString());
        Assert.Equal("[secret]", heard.Properties!.Value.GetProperty("token").GetString());
    }

    /// <summary>What the catalog says of a declared event's members is what every drain is sent: a null where it takes none is the handler's bug.</summary>
    [Fact]
    public async Task A_tracked_event_holding_null_where_its_declaration_takes_none_is_the_handlers_bug()
    {
        var refused = await Build().SendAsync(new HeardWords(["a", null]), Ada, Ct);
        var taken = await Build().SendAsync(new HeardWords(["a"]), Ada, Ct);

        Assert.Equal(ErrorKind.Internal, refused.Error!.Kind);
        Assert.True(taken.IsSuccess);
        Assert.Single(Observed(), e => e.Kind == "custom");
    }

    [Fact]
    public async Task A_read_whose_answer_enumerates_once_answers_it_whole_and_its_event_holds_the_same()
    {
        var answer = await Build().SendAsync(new ReadOnce(), Ada, Ct);

        Assert.Equal([1, 2], answer.Value);
        Assert.Equal("[1,2]", Assert.Single(Observed()).Result!.Value.GetRawText());
    }

    [Fact]
    public async Task A_writes_audit_record_holds_the_answer_its_caller_got()
    {
        var answer = await Build().SendAsync(new Mint("acme"), Ada, Ct);

        Assert.Equal(answer.Value.ToArray(), JsonSerializer.Deserialize<Guid[]>(Assert.Single(_store.Audited).Result!));
    }

    [Fact]
    public async Task A_stream_whose_item_cant_be_written_or_whose_cleanup_throws_closes_failed()
    {
        var dispatcher = Build();
        var halts = await dispatcher.SubscribeJsonAsync(Entry.App, "probe.halts", JsonDocument.Parse("{}").RootElement, Ada, Ct);
        await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var _ in halts.Value.WithCancellation(Ct))
            {
            }
        });
        // Its reader stops after the first item, so the handler's cleanup runs as the stream is disposed.
        var cleanup = await dispatcher.SubscribeAsync(new CleanupFails(), Ada, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in cleanup.Value.WithCancellation(Ct))
            {
                break;
            }
        });

        var closed = Observed().Where(e => e.Kind == "subscription.close").ToDictionary(e => e.Operation!, e => (e.Outcome, e.ErrorCode));
        Assert.Equal(("failed", "internal"), closed["probe.halts"]);
        Assert.Equal(("failed", "internal"), closed["probe.cleanup_fails"]);
    }

    [Fact]
    public async Task A_committed_write_isnt_observed_and_its_audit_record_carries_its_stamps()
    {
        await Build().SendAsync(new Remember("acme", "note", "1234"), Ada, Ct);

        Assert.Empty(Observed());
        var audited = Assert.Single(_store.Audited);
        Assert.Equal((SubjectKind.User, Entry.App), (audited.SubjectKind, audited.Entry));
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal(("user", "app"), (facts.RootElement.GetProperty("subject_kind").GetString(), facts.RootElement.GetProperty("entry").GetString()));
        Assert.Contains("\"[secret]\"", audited.Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_and_a_failure_are_observed_by_what_ended_them_and_an_ignored_operation_isnt()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new Refuse(), Ada, Ct);
        await dispatcher.SendAsync(new Crash(), Ada, Ct);
        await dispatcher.SendAsync(new Polled(), Ada, Ct);

        var observed = Observed();
        var refused = Assert.Single(observed, e => e.Operation == "probe.refuse");
        Assert.Equal(("refused", "probe.refused"), (refused.Outcome, refused.ErrorCode));
        var crashed = Assert.Single(observed, e => e.Operation == "probe.crash");
        Assert.Equal(("failed", "internal", "internal"), (crashed.Outcome, crashed.ErrorKind, crashed.ErrorCode));
        Assert.DoesNotContain(observed, e => e.Operation == "probe.polled");
    }

    [Fact]
    public async Task An_internal_read_is_no_event_unless_its_marked_one()
    {
        var dispatcher = Build();
        await dispatcher.SendAsync(new Lookup(), Ada, Ct);
        await dispatcher.SendAsync(new CountedLookup(), Ada, Ct);

        var observed = Observed();
        Assert.DoesNotContain(observed, e => e.Operation == "probe.lookup");
        Assert.Single(observed, e => e.Operation == "probe.lookup_counted");
    }

    [Fact]
    public async Task An_internal_read_that_is_no_event_still_sends_what_its_handler_tracked()
    {
        await Build().SendAsync(new TrackingLookup("hello"), Ada, Ct);

        var observed = Observed().Where(e => e.Operation == "probe.lookup_tracks").ToList();
        var tracked = Assert.Single(observed);
        Assert.Equal(("custom", "Echo Heard"), (tracked.Kind, tracked.Event));
    }

    /// <summary>A bug failed, whether or not the same call would meet it again; only what the platform said no to is refused.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_bug_is_failed_whether_or_not_it_repeats(bool repeats) =>
        Assert.Equal("failed", EventFacts.Outcome(Error.Internal("trace", repeats)));

    [Fact]
    public async Task A_stream_is_observed_as_it_opens_and_as_it_closes_however_it_ends()
    {
        var dispatcher = Build();
        var ticks = await dispatcher.SubscribeAsync(new Ticks(2), Ada, Ct);
        await foreach (var _ in ticks.Value)
        {
        }
        var crashing = await dispatcher.SubscribeAsync(new CrashingTicks(), Ada, Ct);
        await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var _ in crashing.Value)
            {
            }
        });

        var observed = Observed();
        Assert.Equal(["subscription.open", "subscription.close"], observed.Where(e => e.Operation == "probe.ticks").Select(e => e.Kind));
        Assert.Equal("ok", observed.Single(e => e.Operation == "probe.ticks" && e.Kind == "subscription.close").Outcome);
        var failed = observed.Single(e => e.Operation == "probe.crashing_ticks" && e.Kind == "subscription.close");
        Assert.Equal(("failed", "internal"), (failed.Outcome, failed.ErrorCode));
    }

    [Fact]
    public async Task An_operation_sent_over_http_carries_its_route_and_status_and_a_request_that_never_dispatched_is_no_event()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        var store = new Store();
        builder.Services.AddSingleton(store)
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(new ObservedEvents([_buffer], null))
            .AddLeveeOperations(builder.Configuration);
        await using var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.ContainsKey("X-Anonymous") ? null : Ada);
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        Task<HttpResponseMessage> Post(string name, string body, bool anonymous = false)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/ops/{name}", UriKind.Relative))
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
            if (anonymous)
            {
                request.Headers.Add("X-Anonymous", "1");
            }
            return http.SendAsync(request, Ct);
        }

        using var echoed = await Post("probe.echo", """{"text":"hi"}""");
        using var refused = await Post("probe.refuse", "{}");
        using var remembered = await Post("probe.remember", """{"tenant":"acme","text":"x","pin":"1234"}""");
        using var unknown = await Post("probe.nope", "{}");
        using var signedOut = await Post("probe.echo", """{"text":"hi"}""", anonymous: true);

        var observed = Observed();
        Assert.All(observed, e => Assert.Equal(("operation", "http"), (e.Kind, e.Entry)));
        Assert.Equal(new ProductEventHttp("/ops/{name}", "POST", 200), observed.Single(e => e.Operation == "probe.echo").Http);
        Assert.Equal(new ProductEventHttp("/ops/{name}", "POST", (int)refused.StatusCode), observed.Single(e => e.Operation == "probe.refuse").Http);
        // Two observed (the read, the refusal); the committed write is its audit record's, which keeps the route too. The
        // unknown operation and the signed-out request never reached the dispatcher: telemetry, not product events.
        Assert.Equal(2, observed.Count);
        Assert.Equal(new HttpArrival("/ops/{name}", "POST"), Assert.Single(store.Audited).Http);
    }

    [Fact]
    public async Task How_a_caller_was_established_is_one_of_levees_own_and_recorded_as_it()
    {
        var keyed = new Key("ada", "acme");
        var dispatcher = Build();

        await dispatcher.SendAsync(new Remember("acme", "note", "1234"), keyed, Ct);
        await dispatcher.SendAsync(new Remember("globex", "note", "1234"), keyed, Ct);

        var audited = Assert.Single(_store.Audited);
        Assert.Equal(CredentialKind.ApiKey, audited.Credential);
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal("api_key", facts.RootElement.GetProperty("credential").GetString());
        Assert.Equal("api_key", Assert.Single(Observed()).Credential);
    }

    [Fact]
    public async Task How_an_operation_ended_carries_its_result_redacted()
    {
        var outcomes = new Outcomes();
        var dispatcher = DispatcherTests.Services(_store, outcomes).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new Echo("hi"), Ada, Ct);
        await dispatcher.SendAsync(new Refuse(), Ada, Ct);

        Assert.Equal("{\"said\":\"hi\"}", outcomes.Seen.Single(o => o.Operation.Name == "probe.echo").Result);
        Assert.Null(outcomes.Seen.Single(o => o.Operation.Name == "probe.refuse").Result);
    }

    [Fact]
    public async Task With_no_drain_nothing_is_observed_or_kept_for_one()
    {
        var dispatcher = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new Heard("hi"), Ada, Ct);

        Assert.Null(dispatcher.Events);
    }

    [Fact]
    public void A_drains_filter_selects_by_type_source_and_outcome_and_always_keeps_what_it_lost()
    {
        var filter = new DrainFilter().On<Heard>().Outcomes(ProductEventOutcome.Ok).Where(e => e.Scope is null);
        ProductEvent Of(Type type, string source = "observed", string outcome = "ok") =>
            new() { EventId = "1", Source = source, Kind = "operation", Event = "x", At = default, Outcome = outcome, Declared = type };

        Assert.True(filter.Takes(Of(typeof(Heard))));
        Assert.False(filter.Takes(Of(typeof(Echo))));
        Assert.False(filter.Takes(Of(typeof(Heard), outcome: "refused")));
        Assert.True(filter.Takes(Of(typeof(Echo)) with { Kind = ObservedFacts.DroppedKind }));
        Assert.False(new DrainFilter().Committed().Takes(Of(typeof(Heard))));
        Assert.False(new DrainFilter().Committed().TakesObserved);
    }

    [Fact]
    public void A_drain_leaves_out_what_operators_did_and_keeps_every_other_subjects_and_no_ones()
    {
        var filter = new DrainFilter().WithoutSubjects(SubjectKind.Operator);
        ProductEvent By(string? kind) => new() { EventId = "1", Source = "committed", Kind = "operation", Event = "x", At = default, SubjectKind = kind };

        Assert.False(filter.Takes(By("operator")));
        Assert.All(new[] { "user", "anonymous", "system", null }, kind => Assert.True(filter.Takes(By(kind))));
        Assert.True(new DrainFilter().Takes(By("operator")));
        Assert.True(filter.Takes(By("operator") with { Kind = ObservedFacts.DroppedKind }));
        Assert.True(By("operator").By(SubjectKind.Operator));
        Assert.False(By("user").By(SubjectKind.Operator));
        Assert.False(By(null).By(SubjectKind.User));
        Assert.True(new DrainFilter().Where(e => e.By(SubjectKind.Operator)).Takes(By("operator")));
    }

    [Fact]
    public void A_batch_is_named_by_its_drain_source_and_first_event_so_a_retry_overwrites_it()
    {
        ProductEvent Event(string id) => new() { EventId = id, Source = "committed", Kind = "operation", Event = "x", At = default };
        var first = new EventBatch("warehouse", ProductEventSource.Committed, [Event("0197:1")]);
        var retried = new EventBatch("warehouse", ProductEventSource.Committed, [Event("0197:1"), Event("0198")]);

        Assert.Equal(first.Id, retried.Id);
        Assert.Equal("warehouse.committed.0197-1", first.Id);
    }

    [Fact]
    public async Task The_file_drain_writes_a_file_per_batch_and_a_retry_replaces_it_whole()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"levee-events-{Guid.NewGuid():N}");
        var drain = new JsonLinesEventDrain(directory);
        ProductEvent Event(string id) => new() { EventId = id, Source = "committed", Kind = "operation", Event = "x", At = default };
        try
        {
            await drain.DeliverAsync(new EventBatch("d", ProductEventSource.Committed, [Event("a")]), Ct);
            await drain.DeliverAsync(new EventBatch("d", ProductEventSource.Committed, [Event("a"), Event("b")]), Ct);

            var file = Assert.Single(Directory.GetFiles(directory));
            var lines = await File.ReadAllLinesAsync(file, Ct);
            Assert.Equal(["a", "b"], lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("event_id").GetString()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
