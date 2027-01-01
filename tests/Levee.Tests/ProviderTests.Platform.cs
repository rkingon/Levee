using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Another Levee platform, its client as <c>dotnet levee connect</c> writes one.</summary>
[Provider("sister", Platform = true)]
internal sealed class Sister(ProviderClient<Sister> platform)
{
    [ProviderAction("notes.find", Acts.Reads)]
    public Task<Result<T>> FindAsync<T>(string? nulls, CancellationToken ct) =>
        platform.SendAsync(ProviderRequest.Post("notes.find", new FindSisterNote("n 1")), reply => reply.Answer<T>(nulls), ct);

    [ProviderAction("notes.create", Acts.ByKey)]
    public Task<Result<SisterNote>> CreateAsync(SisterNote input, [SendId] string sendId, CancellationToken ct) =>
        platform.SendAsync(ProviderRequest.Post("notes.create", input).WithIdempotencyKey(sendId), static reply => reply.Answer<SisterNote>(), ct);

    [ProviderAction("notes.watch", Acts.Reads)]
    public Task<Result<ProviderStream<T>>> WatchAsync<T>(string? nulls, CancellationToken ct) =>
        platform.StreamAsync(ProviderRequest.Watch("notes.watch", new FindSisterNote("n 1")), reply => reply.Items<T>(nulls), ct);
}

internal sealed record FindSisterNote(string Id);

internal sealed record SisterNote(string Id, SisterState State, string? By = null);

internal enum SisterState
{
    Draft,
    PaidInFull,
}

/// <summary>A vendor that isn't a Levee platform, read and asked as if it were.</summary>
[Provider("outsider")]
internal sealed class Outsider(ProviderClient<Outsider> client)
{
    [ProviderAction("answer", Acts.Reads)]
    public Task<Result<int>> AnswerAsync(CancellationToken ct) => client.SendAsync(ProviderRequest.Get("a"), static reply => reply.Answer<int>(), ct);

    [ProviderAction("items", Acts.Reads)]
    public Task<Result<ProviderStream<int>>> ItemsAsync(CancellationToken ct) => client.StreamAsync(ProviderRequest.Get("a"), static reply => reply.Items<int>(), ct);

    [ProviderAction("watch", Acts.Reads)]
    public Task<Result<int>> WatchAsync(CancellationToken ct) => client.SendAsync(ProviderRequest.Watch("a", new FindSisterNote("1")), static reply => reply.Read<int>(), ct);
}

/// <summary>A vendor whose answer is read as it reached the wire: its status, its media type and its body.</summary>
[Provider("plain")]
internal sealed class Plain(ProviderClient<Plain> client)
{
    [ProviderAction("answered", Acts.Reads)]
    public Task<Result<string>> AnsweredAsync(CancellationToken ct) => client.SendAsync(ProviderRequest.Get("a"), static reply =>
        Result<string>.Success($"{(int)reply.Status} {reply.Header("Content-Type")?.Split(';')[0] ?? "none"} {(reply.Header("Content-Type") is null ? "" : System.Text.Encoding.UTF8.GetString(reply.Bytes("application/json").Value))}"), ct);
}

[Provider("renamed", Platform = true, Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class Renamed;

public sealed partial class ProviderTests
{
    private TClient Platform<TClient>(string address = "https://sister.test/ops/")
        where TClient : class
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        services.AddLeveeProvider<TClient>(http => http.BaseAddress = new Uri(address), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        return services.BuildServiceProvider().GetRequiredService<TClient>();
    }

    private static string Problem(int status, string code, ErrorKind kind, string detail = "It said so.") =>
        JsonSerializer.Serialize(new ProblemView("t", status, detail, code, kind, kind is ErrorKind.Unavailable, "abc", null), LeveeJson.Options);

    /// <summary>A subscription's last event, where it ends with a failure.</summary>
    private static string Ended(int status, string code, ErrorKind kind) => $"event: error\ndata: {Problem(status, code, kind)}\n\n";

    [Theory]
    [InlineData("https://sister.test")]
    [InlineData("https://sister.test/")]
    [InlineData("https://sister.test/ops")]
    [InlineData("https://sister.test/ops/")]
    public async Task A_platforms_operation_is_sent_under_its_operations_address_however_its_setting_writes_it(string address)
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"n 1","state":"paidInFull","later":{"a":1}}""");

        var found = await Platform<Sister>(address).FindAsync<SisterNote>(null, Ct);

        Assert.Equal(new SisterNote("n 1", SisterState.PaidInFull), found.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://sister.test/ops/notes.find", """{"id":"n 1"}"""), (sent.Method, sent.Uri.AbsoluteUri, sent.Body));
    }

    [Fact]
    public async Task A_platforms_result_is_read_whatever_its_contract_has_at_its_root()
    {
        var sister = Platform<Sister>();
        _transport.Then(HttpStatusCode.OK, "[1,2]").Then(HttpStatusCode.OK, "7").Then(HttpStatusCode.OK, "null").Then(HttpStatusCode.OK, "null")
            .Then(HttpStatusCode.OK, """["a",null]""").Then(HttpStatusCode.OK, "\"AQI=\"").Then(HttpStatusCode.OK, "{}");

        Assert.Equal([1, 2], (await sister.FindAsync<IReadOnlyList<int>>(null, Ct)).Value);
        Assert.Equal(7, (await sister.FindAsync<int>(null, Ct)).Value);
        Assert.Null((await sister.FindAsync<int?>(null, Ct)).Value);
        Assert.Null((await sister.FindAsync<SisterNote?>("?", Ct)).Value);
        Assert.Equal(["a", null], (await sister.FindAsync<IReadOnlyList<string?>>("!<?>", Ct)).Value);
        Assert.Equal([1, 2], (await sister.FindAsync<byte[]>("!<!>", Ct)).Value);
        Assert.Equal(Unit.Value, (await sister.FindAsync<Unit>(null, Ct)).Value);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"id":null,"state":"draft"}""")]
    [InlineData("""{"id":"1","state":"gone"}""")]
    [InlineData("<html>signed out</html>")]
    public async Task An_answer_its_contract_doesnt_have_is_unexpected_and_never_quoted(string body)
    {
        _transport.Then(HttpStatusCode.OK, body);

        var found = await Platform<Sister>().FindAsync<SisterNote>("!", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, found.Error!.Code);
        Assert.DoesNotContain("signed out", found.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_platforms_failure_keeps_the_code_and_kind_it_said()
    {
        _transport.Then(HttpStatusCode.NotFound, Problem(404, "note.missing", ErrorKind.NotFound)).Then(HttpStatusCode.Conflict, Problem(409, "note.taken", ErrorKind.Conflict))
            .Then(HttpStatusCode.NotFound, "<html>no such page</html>");
        var sister = Platform<Sister>();

        var missing = await sister.FindAsync<SisterNote>(null, Ct);
        var taken = await sister.FindAsync<SisterNote>(null, Ct);
        var page = await sister.FindAsync<SisterNote>(null, Ct);

        Assert.Equal(("note.missing", ErrorKind.NotFound), (missing.Error!.Code, missing.Error.Kind));
        Assert.Equal(("note.taken", ErrorKind.Conflict), (taken.Error!.Code, taken.Error.Kind));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, page.Error!.Code);
    }

    [Fact]
    public async Task A_write_whose_answer_was_lost_is_sent_again_under_the_same_key()
    {
        _transport.Then((_, _) => throw new HttpRequestException(HttpRequestError.ResponseEnded)).Then(HttpStatusCode.OK, """{"id":"1","state":"draft"}""");

        var made = await Charging(() => Platform<Sister>().CreateAsync(new("1", SisterState.Draft), "send-1", Ct));

        Assert.True(made.IsSuccess, made.Error?.Message);
        var keys = _transport.Sent.Select(s => s.Key).ToList();
        Assert.Equal(2, keys.Count);
        Assert.NotNull(keys[0]);
        Assert.Equal(keys[0], keys[1]);
    }

    [Fact]
    public async Task A_platforms_subscription_is_its_items_until_it_says_its_done()
    {
        _transport.Then((_, _) => Task.FromResult(EventStream(
            ": open\n\nevent: ping\ndata: {}\n\ndata: {\"id\":\"1\",\"state\":\"draft\"}\n\ndata: {\"id\":\"2\",\"state\":\"paidInFull\",\"by\":\"ada\"}\n\nevent: completed\ndata: {}\n\n")));

        await using var stream = (await Platform<Sister>().WatchAsync<SisterNote>(null, Ct)).Value;

        Assert.Equal([new("1", SisterState.Draft), new("2", SisterState.PaidInFull, "ada")], await All(stream, Ct));
        Assert.Equal("https://sister.test/ops/notes.watch/events?input=%7B%22id%22%3A%22n%201%22%7D", Assert.Single(_transport.Sent).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("data: 1\n\n", LeveeErrors.ProviderUnavailable)]
    [InlineData("data: 1\n\nevent: error\ndata: signed out\n\n", LeveeErrors.ProviderUnexpectedResponse)]
    [InlineData("data: 1\n\nevent: error\ndata: {\"title\":\"t\",\"status\":500,\"detail\":\"d\",\"code\":\"note.closed\",\"kind\":\"forbidden\",\"transient\":false,\"trace\":\"t\",\"errors\":null}\n\n", LeveeErrors.ProviderUnexpectedResponse)]
    [InlineData("data: 1\n\ndata: null\n\nevent: completed\ndata: {}\n\n", LeveeErrors.ProviderUnexpectedResponse)]
    public async Task A_platforms_subscription_that_ends_short_fails_with_why(string events, string code)
    {
        _transport.Then((_, _) => Task.FromResult(EventStream(events)));

        await using var stream = (await Platform<Sister>().WatchAsync<int>(null, Ct)).Value;
        var items = stream.GetAsyncEnumerator(Ct);

        Assert.True(await items.MoveNextAsync());
        Assert.Equal(1, items.Current);
        Assert.Equal(code, (await Assert.ThrowsAsync<OperationFailedException>(async () => await items.MoveNextAsync())).Error.Code);
    }

    /// <summary>What a retry or a wait answers is the provider client's, as at any vendor, whatever the platform's body says, and the same after a stream's first item as answered to a call.</summary>
    [Theory]
    [InlineData(500, LeveeErrors.Internal, ErrorKind.Internal, LeveeErrors.ProviderUnavailable)]
    [InlineData(503, "notes.down", ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable)]
    [InlineData(429, LeveeErrors.QuotaExceeded, ErrorKind.Unavailable, LeveeErrors.ProviderRateLimited)]
    public async Task A_platforms_fault_mid_stream_is_the_one_a_call_answers(int status, string said, ErrorKind kind, string code)
    {
        // Too long a wait to send again within the call.
        _transport.Then((HttpStatusCode)status, Problem(status, said, kind), r => r.Headers.Add("Retry-After", "3600"));
        var called = (await Platform<Sister>().FindAsync<SisterNote>(null, Ct)).MapRefusals().Error!;
        _transport.Then((_, _) => Task.FromResult(EventStream("data: 1\n\n" + Ended(status, said, kind))));

        await using var stream = (await Platform<Sister>().WatchAsync<int>(null, Ct)).MapRefusals(_ => throw new InvalidOperationException("Not the platform's to map.")).Value;
        var ended = (await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct))).Error;

        Assert.Equal((code, ErrorKind.Unavailable, true), (ended.Code, ended.Kind, ended.Transient));
        Assert.Equal((called.Code, called.Kind, called.Transient), (ended.Code, ended.Kind, ended.Transient));
    }

    [Fact]
    public async Task A_platforms_subscription_refused_before_it_opened_keeps_the_code_it_said()
    {
        _transport.Then(HttpStatusCode.Forbidden, Problem(403, "access.denied", ErrorKind.Forbidden));

        var refused = await Platform<Sister>().WatchAsync<int>(null, Ct);

        Assert.Equal(("access.denied", ErrorKind.Forbidden), (refused.Error!.Code, refused.Error.Kind));
    }

    [Fact]
    public async Task A_platforms_refusal_is_mapped_or_is_the_providers_answer_unexpected()
    {
        _transport.Then(HttpStatusCode.NotFound, Problem(404, "note.missing", ErrorKind.NotFound)).Then(HttpStatusCode.Conflict, Problem(409, "note.taken", ErrorKind.Conflict))
            .Then(HttpStatusCode.BadRequest, Problem(400, LeveeErrors.InvalidInput, ErrorKind.Validation)).Then(HttpStatusCode.Forbidden, Problem(403, "note.closed", ErrorKind.Forbidden))
            .Then(HttpStatusCode.OK, """{"id":"1","state":"draft"}""");
        var sister = Platform<Sister>();
        async Task<Result<SisterNote>> Find() => (await sister.FindAsync<SisterNote>(null, Ct)).MapRefusals(e => e.Code switch
        {
            "note.missing" => Error.Validation("notes.unknown", "No such note."),
            "note.closed" => e,
            _ => null,
        });

        Assert.Equal(Error.Validation("notes.unknown", "No such note."), (await Find()).Error);
        var taken = (await Find()).Error!;
        Assert.Equal((LeveeErrors.ProviderUnexpectedResponse, "sister notes.find failed with note.taken, which its adapter doesn't map."), (taken.Code, taken.Message));
        // The platform's word on what the adapter sent it, never on what this app's caller did.
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, (await Find()).Error!.Code);
        Assert.Equal("note.closed", (await Find()).Error!.Code);
        Assert.Equal("1", (await Find()).Value.Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, LeveeErrors.ProviderRateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LeveeErrors.ProviderUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized, LeveeErrors.ProviderUnexpectedResponse)]
    public async Task What_the_call_itself_failed_with_passes_unmapped(HttpStatusCode status, string code)
    {
        _transport.Then(status, "<html></html>", r => r.Headers.Add("Retry-After", "3600"));

        var found = await Platform<Sister>().FindAsync<SisterNote>(null, Ct);

        Assert.Equal(code, found.Error!.Code);
        Assert.Equal(found.Error, found.MapRefusals(_ => throw new InvalidOperationException("Not the platform's to map.")).Error);
    }

    [Fact]
    public async Task A_platforms_refusal_mid_stream_is_mapped_as_it_comes()
    {
        var events = "data: 1\n\n" + Ended(403, "note.closed", ErrorKind.Forbidden);
        for (var i = 0; i < 3; i++)
        {
            _transport.Then((_, _) => Task.FromResult(EventStream(events)));
        }
        var sister = Platform<Sister>();
        async Task<string> EndsWith(Func<Result<ProviderStream<int>>, Result<ProviderStream<int>>> mapped)
        {
            await using var stream = mapped(await sister.WatchAsync<int>(null, Ct)).Value;
            return (await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct))).Error.Code;
        }

        Assert.Equal("note.closed", await EndsWith(watched => watched));
        Assert.Equal("notes.ended", await EndsWith(watched => watched.MapRefusals(_ => Error.Conflict("notes.ended", "It ended."))));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, await EndsWith(watched => watched.MapRefusals()));
    }

    /// <summary>A failure is mapped the same whether the platform said it before the stream opened or after.</summary>
    [Fact]
    public async Task A_refusal_mapped_twice_keeps_what_the_first_answered()
    {
        _transport.Then(HttpStatusCode.Forbidden, Problem(403, "note.closed", ErrorKind.Forbidden)).Then((_, _) => Task.FromResult(EventStream(
            Ended(403, "note.closed", ErrorKind.Forbidden))));
        var sister = Platform<Sister>();
        async Task<Result<ProviderStream<int>>> Watch() =>
            (await sister.WatchAsync<int>(null, Ct)).MapRefusals(_ => Error.Conflict("notes.ended", "It ended.")).MapRefusals();

        Assert.Equal("notes.ended", (await Watch()).Error!.Code);
        await using var stream = (await Watch()).Value;
        Assert.Equal("notes.ended", (await Assert.ThrowsAsync<OperationFailedException>(() => All(stream, Ct))).Error.Code);
    }

    /// <summary>A client of <typeparamref name="TClient"/> in Development, each action answered by <paramref name="answer"/> as a generated dispatch would.</summary>
    private (TClient Client, ServiceProvider Built) StoodIn<TClient>(Func<string, StandInAnswer?> answer)
        where TClient : class
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new DroppedProviderTests.Development());
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        StandInRegistry.Add<TClient>(services, typeof(SisterStandIn), null, (_, action, _) => answer(action));
        services.AddLeveeProvider<TClient>(http => http.BaseAddress = new Uri("https://sister.test/ops/")).ConfigurePrimaryHttpMessageHandler(() => _transport);
        var built = services.BuildServiceProvider();
        return (built.GetRequiredService<TClient>(), built);
    }

    [Fact]
    public async Task A_platforms_stand_in_refuses_by_code_and_an_operation_it_leaves_unanswered_is_named()
    {
        var (sister, built) = StoodIn<Sister>(action => action == "notes.find" ? (StandInAnswer)Http.Vendor.Refuses(Error.NotFound("note.missing", "No such note.")) : null);
        await using var _ = built;

        var missing = await sister.FindAsync<SisterNote>(null, Ct);
        var unanswered = await Assert.ThrowsAsync<InvalidOperationException>(() => sister.WatchAsync<int>(null, Ct));

        Assert.Equal(("note.missing", ErrorKind.NotFound, "No such note."), (missing.Error!.Code, missing.Error.Kind, missing.Error.Message));
        Assert.Contains("sister notes.watch has no answer in SisterStandIn", unanswered.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    private sealed class SisterStandIn;

    /// <summary>Three answers a platform's stand-in gives apart: nothing, a null its contract takes, and Unit, which the platform's wire writes as JSON.</summary>
    [Fact]
    public async Task A_platforms_stand_in_answers_a_null_a_unit_or_nothing_each_as_the_platform_would()
    {
        StandInAnswer? next = null;
        var (sister, built) = StoodIn<Sister>(_ => next);
        await using var _ = built;

        next = StandInAnswer<SisterNote?>.Success(null);
        var none = await sister.FindAsync<SisterNote?>("?", Ct);
        var refused = await sister.FindAsync<SisterNote>("!", Ct);
        next = (StandInAnswer<Unit>)Unit.Value;
        var done = await sister.FindAsync<Unit>(null, Ct);
        IReadOnlyList<int> list = [1, 2];
        next = StandInAnswer<IReadOnlyList<int>>.Success(list);
        var listed = await sister.FindAsync<IReadOnlyList<int>>(null, Ct);
        next = StandInAnswer<int?>.Success(null);
        var noCount = await sister.FindAsync<int?>(null, Ct);
        next = null;
        var unanswered = await Assert.ThrowsAsync<InvalidOperationException>(() => sister.FindAsync<Unit>(null, Ct));

        Assert.True(none.IsSuccess, none.Error?.Message);
        Assert.Null(none.Value);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, refused.Error!.Code);
        Assert.Equal(Unit.Value, done.Value);
        Assert.Equal([1, 2], listed.Value);
        Assert.True(noCount.IsSuccess, noCount.Error?.Message);
        Assert.Null(noCount.Value);
        Assert.Contains("sister notes.find has no answer in SisterStandIn", unanswered.Message, StringComparison.Ordinal);
    }

    /// <summary>A vendor's Unit is read as no body, so its stand-in sends none; one written as a record is sent as written.</summary>
    [Fact]
    public async Task A_vendors_unit_is_answered_with_no_body_and_one_written_as_json_as_written()
    {
        StandInAnswer? next = null;
        var (plain, built) = StoodIn<Plain>(_ => next);
        await using var _ = built;

        next = (StandInAnswer<Unit>)Unit.Value;
        var typed = await plain.AnsweredAsync(Ct);
        next = StandInAnswer.Json(HttpStatusCode.Created, Unit.Value);
        var written = await plain.AnsweredAsync(Ct);

        Assert.Equal("200 none ", typed.Value);
        Assert.Equal("201 application/json {}", written.Value);
    }

    [Fact]
    public async Task A_platforms_stand_in_answers_a_subscription_with_its_items_then_its_end()
    {
        StandInAnswer? next = null;
        var (sister, built) = StoodIn<Sister>(_ => next);
        await using var _ = built;
        async Task<List<T>> Watched<T>(string? nulls)
        {
            await using var stream = (await sister.WatchAsync<T>(nulls, Ct)).Value;
            return await All(stream, Ct);
        }

        next = StandInItems<SisterNote>.Of(new("1", SisterState.Draft), new("2", SisterState.PaidInFull, "ada"));
        Assert.Equal([new("1", SisterState.Draft), new("2", SisterState.PaidInFull, "ada")], await Watched<SisterNote>(null));
        next = StandInItems<SisterNote>.Of();
        Assert.Empty(await Watched<SisterNote>(null));
        next = StandInItems<SisterNote?>.Of(null, new("3", SisterState.Draft));
        Assert.Equal([null, new("3", SisterState.Draft)], await Watched<SisterNote?>("?"));
    }

    [Fact]
    public async Task A_platforms_stand_in_ends_a_subscription_with_its_failure_or_refuses_it_before_it_opens()
    {
        StandInAnswer? next = null;
        var (sister, built) = StoodIn<Sister>(_ => next);
        await using var _ = built;

        next = StandInItems<int>.Of(1).ThenFails(Error.Forbidden("note.closed", "It closed."));
        await using (var stream = (await sister.WatchAsync<int>(null, Ct)).Value)
        {
            var items = stream.GetAsyncEnumerator(Ct);
            Assert.True(await items.MoveNextAsync());
            Assert.Equal(1, items.Current);
            Assert.Equal("note.closed", (await Assert.ThrowsAsync<OperationFailedException>(async () => await items.MoveNextAsync())).Error.Code);
        }
        next = (StandInItems<int>)Http.Vendor.Refuses(Error.Forbidden("access.denied", "Not yours."));
        var refused = await sister.WatchAsync<int>(null, Ct);

        Assert.Equal(("access.denied", ErrorKind.Forbidden), (refused.Error!.Code, refused.Error.Kind));
    }

    [Fact]
    public async Task Only_a_provider_declared_a_platform_is_read_or_asked_as_one()
    {
        _transport.Then(HttpStatusCode.OK, "1");
        var outsider = Platform<Outsider>();

        foreach (var (send, what) in new (Func<Task>, string)[] { (() => outsider.AnswerAsync(Ct), "reply.Answer"), (() => outsider.ItemsAsync(Ct), "reply.Items"), (() => outsider.WatchAsync(Ct), "ProviderRequest.Watch") })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(send);
            Assert.Contains(what, refused.Message, StringComparison.Ordinal);
            Assert.Contains("Fix: where it is one, [Provider(\"outsider\", Platform = true)]", refused.Message, StringComparison.Ordinal);
        }
        Assert.Contains("with no Naming", Assert.Throws<InvalidOperationException>(() => Platform<Renamed>()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_read_with_a_type_that_holds_the_platform_to_nothing_is_refused()
    {
        _transport.Then(HttpStatusCode.OK, "{}");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Platform<Sister>().FindAsync<JsonElement>(null, Ct));

        Assert.Contains("sister notes.find reads its answer with reply.Answer<JsonElement>", refused.Message, StringComparison.Ordinal);
    }
}
