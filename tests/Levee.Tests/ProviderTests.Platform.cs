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
        JsonSerializer.Serialize(new ProblemView("t", status, detail, code, kind, false, "abc", null), LeveeJson.Options);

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
    [InlineData("null", "!")]
    [InlineData("""{"id":null,"state":"draft"}""", "!")]
    [InlineData("""{"id":"1","state":"gone"}""", "!")]
    [InlineData("<html>signed out</html>", "!")]
    public async Task An_answer_its_contract_doesnt_have_is_unexpected_and_never_quoted(string body, string nulls)
    {
        _transport.Then(HttpStatusCode.OK, body);

        var found = await Platform<Sister>().FindAsync<SisterNote>(nulls, Ct);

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

    /// <summary>What a retry or a wait answers is the provider client's, as at any vendor, whatever the platform's body says.</summary>
    [Fact]
    public async Task A_platform_busy_or_down_is_a_provider_busy_or_down()
    {
        _transport.Then(HttpStatusCode.TooManyRequests, Problem(429, "quota.exceeded", ErrorKind.Unavailable), r => r.Headers.Add("Retry-After", "3600"));
        Assert.Equal(LeveeErrors.ProviderRateLimited, (await Platform<Sister>().FindAsync<SisterNote>(null, Ct)).Error!.Code);

        _transport.Then(HttpStatusCode.ServiceUnavailable, Problem(503, "vendor.busy", ErrorKind.Unavailable));
        Assert.Equal(LeveeErrors.ProviderUnavailable, (await Platform<Sister>().FindAsync<SisterNote>(null, Ct)).Error!.Code);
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
    [InlineData("data: 1\n\nevent: error\ndata: {\"title\":\"t\",\"status\":403,\"detail\":\"d\",\"code\":\"note.closed\",\"kind\":\"forbidden\",\"transient\":false,\"trace\":\"t\",\"errors\":null}\n\n", "note.closed")]
    [InlineData("data: 1\n\nevent: error\ndata: signed out\n\n", LeveeErrors.ProviderUnexpectedResponse)]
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

    [Fact]
    public async Task A_platforms_subscription_refused_before_it_opened_keeps_the_code_it_said()
    {
        _transport.Then(HttpStatusCode.Forbidden, Problem(403, "access.denied", ErrorKind.Forbidden));

        var refused = await Platform<Sister>().WatchAsync<int>(null, Ct);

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
