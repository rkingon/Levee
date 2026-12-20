using System.Net;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

public sealed class HttpTests : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly HttpClient _http;

    public HttpTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        _app = builder.Build();
        // The host's authentication is a lookup: a key, a session.
        _app.MapLeveeOperations(async http =>
        {
            await Task.Yield();
            return http.Request.Headers.Authorization.ToString() switch
            {
                "Bearer ada" => new Member("ada", "acme"),
                // A token with no sub, made into a principal anyway.
                "Bearer nosub" => new Member(http.Request.Headers["X-Sub"].ToString(), "acme"),
                _ => null,
            };
        });
        _app.StartAsync().GetAwaiter().GetResult();
        _http = _app.GetTestClient();
        _http.DefaultRequestHeaders.Authorization = new("Bearer", "ada");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task The_catalog_shows_schemas_and_metadata_but_not_internal_operations()
    {
        using var response = await _http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var operations = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.DoesNotContain(operations.EnumerateArray(), o => o.GetProperty("name").GetString() == "auth.sign_in");
        var remember = operations.EnumerateArray().Single(o => o.GetProperty("name").GetString() == "probe.remember");
        Assert.True(remember.GetProperty("input").GetProperty("properties").GetProperty("pin").GetProperty("writeOnly").GetBoolean());
        var speak = operations.EnumerateArray().Single(o => o.GetProperty("name").GetString() == "probe.speak");
        Assert.Equal("outside", speak.GetProperty("metadata").GetProperty("Turn").GetProperty("reach").GetString());
    }

    [Fact]
    public async Task The_catalog_keys_each_metadata_attribute_apart_each_an_object_as_its_earlier_readers_read_it()
    {
        using var response = await _http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, body);

        var speak = JsonSerializer.Deserialize<EarlierOperation[]>(body, LeveeJson.Options)!.Single(o => o.Name == "probe.speak").Metadata;

        Assert.Equal(["Turn", "Label#1", "Label#2", "Levee.Tests.Kind", "Levee.Tests.KindAttribute", "Levee.Tests.Elsewhere.KindAttribute"], speak.Keys);
        Assert.Equal(("outside", true), (speak["Turn"]["reach"]!.GetValue<string>(), speak["Turn"]["pinned"]!.GetValue<bool>()));
        Assert.Equal(["first", "second", "bare", "suffixed", "elsewhere"],
            [speak["Label#1"]["text"]!.GetValue<string>(), speak["Label#2"]["text"]!.GetValue<string>(), speak["Levee.Tests.Kind"]["of"]!.GetValue<string>(),
                speak["Levee.Tests.KindAttribute"]["of"]!.GetValue<string>(), speak["Levee.Tests.Elsewhere.KindAttribute"]["of"]!.GetValue<string>()]);
    }

    /// <summary>GET /ops' answer as 0.19 wrote it, read strictly: every metadata value an object.</summary>
    private sealed record EarlierOperation(string Name, string Summary, string Access, string Effects, string Idempotency, bool ReadOnly, bool Streams,
        System.Text.Json.Nodes.JsonNode Input, System.Text.Json.Nodes.JsonNode Result, IReadOnlyList<string> Errors, IReadOnlyList<string> Refusals,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonObject> Metadata);

    [Fact]
    public async Task The_catalog_shows_each_numbers_unit_in_its_input_and_result()
    {
        using var response = await _http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var operations = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        var quote = operations.EnumerateArray().Single(o => o.GetProperty("name").GetString() == "probe.price_quote");

        Assert.Equal("USD", quote.GetProperty("input").GetProperty("properties").GetProperty("amount").GetProperty(LeveeJson.UnitKeyword).GetString());
        Assert.Equal("cent", quote.GetProperty("result").GetProperty("properties").GetProperty("fee").GetProperty(LeveeJson.UnitKeyword).GetString());
    }

    [Fact]
    public async Task A_result_its_contract_lets_be_null_is_shown_as_one()
    {
        using var response = await _http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var operations = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        string[] Types(string name) => [.. operations.EnumerateArray().Single(o => o.GetProperty("name").GetString() == name)
            .GetProperty("result").GetProperty("type").EnumerateArray().Select(t => t.GetString()!)];

        Assert.Equal(["string", "null"], Types("probe.maybe_said"));
    }

    [Fact]
    public async Task A_principal_the_host_made_without_a_subject_is_answered_internal_and_runs_nothing()
    {
        var store = _app.Services.GetRequiredService<Store>();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/ops/probe.remember", UriKind.Relative))
        {
            Content = new StringContent("""{"tenant":"acme","text":"milk","pin":"1234"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new("Bearer", "nosub");
        request.Headers.Add("X-Sub", " ");

        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        // The host's bug, not a caller to retry: never caller.unconfirmed, which is transient.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(LeveeErrors.Internal, problem.GetProperty("code").GetString());
        Assert.False(problem.GetProperty("transient").GetBoolean());
        Assert.Empty(store.Begun);
        Assert.Empty(store.Audited);
    }

    private async Task<(HttpResponseMessage Response, JsonElement Problem)> Post(string name, string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await _http.PostAsync(new Uri($"/ops/{name}", UriKind.Relative), content, TestContext.Current.CancellationToken);
        return (response, JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement);
    }

    private async Task<(HttpStatusCode Status, string Body)> PostKeyed(string name, string body, params string[] keys)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/ops/{name}", UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        foreach (var key in keys)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }
        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_idempotency_key_makes_a_write_safe_to_send_again()
    {
        var body = $$"""{"tenant":"acme","name":"{{Guid.NewGuid():N}}"}""";

        var first = await PostKeyed("probe.count", body, "k1");
        var again = await PostKeyed("probe.count", body, "k1");
        var twice = await PostKeyed("probe.count", body, "k1", "k2");

        Assert.Equal((HttpStatusCode.OK, "1"), first);
        Assert.Equal(first, again);
        Assert.Equal(HttpStatusCode.BadRequest, twice.Status);
        Assert.Contains(LeveeErrors.InvalidIdempotencyKey, twice.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keyed_write_answers_the_wire_it_kept_however_its_converters_write()
    {
        var body = $$"""{"tenant":"acme","name":"{{Guid.NewGuid():N}}"}""";

        var first = await PostKeyed("probe.stamp", body, "k1");
        var again = await PostKeyed("probe.stamp", body, "k1");

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(first, again);
    }

    [Fact]
    public async Task A_failure_is_a_problem_with_its_code_kind_and_trace()
    {
        var (response, problem) = await Post("probe.refuse", "{}");
        using var owned = response;

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(("Bad Request", 400, "probe.refused", "validation", false),
            (problem.GetProperty("title").GetString(), problem.GetProperty("status").GetInt32(), problem.GetProperty("code").GetString(),
                problem.GetProperty("kind").GetString(), problem.GetProperty("transient").GetBoolean()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("trace").GetString()));
    }

    [Fact]
    public async Task A_bug_is_a_500_with_only_the_trace_to_find_it_by()
    {
        var (response, problem) = await Post("probe.crash", "{}");
        using var owned = response;

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(("internal", true), (problem.GetProperty("code").GetString(), problem.GetProperty("transient").GetBoolean()));
        Assert.Contains(problem.GetProperty("trace").GetString()!, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("bug", problem.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unavailable_says_when_to_retry()
    {
        var (response, problem) = await Post("probe.busy", "{}");
        using var owned = response;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), response.Headers.RetryAfter!.Delta);
        Assert.True(problem.GetProperty("transient").GetBoolean());
    }

    [Fact]
    public async Task Malformed_input_names_the_field()
    {
        var (response, problem) = await Post("probe.echo", """{"text":5}""");
        using var owned = response;

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("input.invalid", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("$.text", out _), problem.GetRawText());
    }

    [Fact]
    public async Task The_catalog_lists_what_each_operation_fails_with()
    {
        using var response = await _http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var operations = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        var refuse = operations.EnumerateArray().Single(o => o.GetProperty("name").GetString() == "probe.refuse");
        Assert.Equal(["probe.refused"], refuse.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("access.tenant", refuse.GetProperty("refusals").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task The_catalog_lists_a_caller_what_the_policy_lists_them_and_no_shared_cache_keeps_it()
    {
        await using var app = await Listing(new ListingAccess());
        using var http = app.GetTestClient();

        using var listed = await http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        using var hidden = await http.PostAsync(new Uri("/ops/platform.reset", UriKind.Relative), null, TestContext.Current.CancellationToken);
        var operations = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.Equal(["probe.echo"], operations.EnumerateArray().Select(o => o.GetProperty("name").GetString()));
        Assert.True(listed.Headers.CacheControl?.Private);
        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
    }

    [Fact]
    public async Task The_catalogs_listing_keeps_what_the_host_forbids_caches_and_drops_what_it_shares()
    {
        await using var app = await Listing(new ListingAccess(), "no-store, public, s-maxage=60");
        using var http = app.GetTestClient();

        using var listed = await http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);

        var cache = listed.Headers.CacheControl!;
        Assert.True(cache.NoStore);
        Assert.True(cache.Private);
        Assert.False(cache.Public);
        Assert.Null(cache.SharedMaxAge);
    }

    [Fact]
    public async Task A_listing_policy_that_throws_answers_internal_never_every_operation()
    {
        await using var app = await Listing(new BrokenListing());
        using var http = app.GetTestClient();

        using var listed = await http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        var problem = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.Equal(HttpStatusCode.InternalServerError, listed.StatusCode);
        Assert.Equal("internal", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_catalog_lists_a_caller_the_apps_admission_refuses_nothing_and_one_it_admits_what_the_policy_lists()
    {
        await using var suspended = await Listing(new ListingAccess(), subject: "suspended-1",
            more: s => s.AddSingleton<ListingLog>().AddScoped<IAdmission, SuspendedAdmission>());
        await using var standing = await Listing(new ListingAccess(), more: s => s.AddSingleton<ListingLog>().AddScoped<IAdmission, SuspendedAdmission>());
        using var refusedHttp = suspended.GetTestClient();
        using var admittedHttp = standing.GetTestClient();

        using var refused = await refusedHttp.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        using var called = await refusedHttp.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), Json("""{"text":"hi"}"""), TestContext.Current.CancellationToken);
        using var admitted = await admittedHttp.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Empty(JsonDocument.Parse(await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.EnumerateArray());
        Assert.True(refused.Headers.CacheControl?.Private);
        Assert.Equal(HttpStatusCode.Forbidden, called.StatusCode);
        Assert.Equal(["probe.echo"], JsonDocument.Parse(await admitted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement
            .EnumerateArray().Select(o => o.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task An_operation_only_an_admission_hides_is_left_out_of_the_catalog_and_still_runs_when_called()
    {
        await using var app = await Listing(new GrantingAccess(), more: s => s.AddSingleton<ListingLog>().AddScoped<IAdmission, HidesEcho>());
        using var http = app.GetTestClient();

        using var listed = await http.GetAsync(new Uri("/ops", UriKind.Relative), TestContext.Current.CancellationToken);
        using var called = await http.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), Json("""{"text":"hi"}"""), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.EnumerateArray(),
            o => o.GetProperty("name").GetString() == "probe.echo");
        Assert.Equal(HttpStatusCode.OK, called.StatusCode);
    }

    private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");

    /// <summary>The catalog over HTTP as <paramref name="subject"/>, granted <c>probe.echo</c>, behind a host that may set its own caching first.</summary>
    private static async Task<WebApplication> Listing(IAccessPolicy policy, string? cacheControl = null, string subject = "agent",
        Action<IServiceCollection>? more = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton(policy)
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        more?.Invoke(builder.Services);
        var app = builder.Build();
        if (cacheControl is not null)
        {
            app.Use((http, next) =>
            {
                http.Response.Headers.CacheControl = cacheControl;
                return next(http);
            });
        }
        app.MapLeveeOperations(_ => new Granted(subject, "probe.echo"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [Fact]
    public async Task A_stream_that_fails_ends_with_an_error_event()
    {
        using var response = await _http.GetAsync(new Uri("/ops/probe.crashing_ticks/events", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("data: {\"number\":1}", body, StringComparison.Ordinal);
        Assert.Contains("event: error", body, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"internal\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_its_handler_ended_says_so_last_and_one_that_failed_doesnt()
    {
        var ended = await _http.GetStringAsync(new Uri("/ops/probe.ticks/events?input=" + Uri.EscapeDataString("""{"count":2}"""), UriKind.Relative),
            TestContext.Current.CancellationToken);
        var failed = await _http.GetStringAsync(new Uri("/ops/probe.crashing_ticks/events", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.EndsWith("data: {\"number\":2}\n\nevent: completed\ndata: \n\n", ended, StringComparison.Ordinal);
        Assert.Contains("event: error", failed, StringComparison.Ordinal);
        Assert.DoesNotContain("event: completed", failed, StringComparison.Ordinal);
    }

    /// <summary>A stopping host ends its watches as it disposes them, which a handler reads as its stream ending.</summary>
    [Fact]
    public async Task A_stream_whose_handler_ends_as_the_host_stops_isnt_said_to_be_done()
    {
        var key = Guid.NewGuid().ToString();
        using var response = await _http.GetAsync(new Uri("/ops/probe.until_told/events?input=" + Uri.EscapeDataString($$"""{"key":"{{key}}"}"""), UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        while (await reader.ReadLineAsync(TestContext.Current.CancellationToken) is { } line && line != "data: {\"number\":1}")
        {
        }

        _app.Lifetime.StopApplication();
        UntilToldHandler.Tell(key);
        var rest = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("completed", rest, StringComparison.Ordinal);
    }

    /// <summary>Kestrel waits out its open requests as it stops: an open stream that didn't end then would hold the whole grace period.</summary>
    [Fact]
    public async Task An_open_stream_ends_as_the_host_stops_so_it_stops_at_once()
    {
        await using var app = await StartedAsync(new TestAccess());
        using var http = Client(app);
        using var response = await http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("event: keepalive", await reader.ReadLineAsync(TestContext.Current.CancellationToken));

        // Far short of the grace period, so only a stream that ended can let it stop in time.
        await app.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("completed", await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_whose_recheck_is_under_way_ends_as_the_host_stops()
    {
        var access = new WaitingAccess(allowed: 1);
        await using var app = await StartedAsync(access);
        using var http = Client(app);
        using var response = await http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await access.Waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await app.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var rest = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("completed", rest, StringComparison.Ordinal);
        Assert.DoesNotContain("error", rest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_still_opening_as_the_host_stops_is_answered_unavailable()
    {
        var access = new WaitingAccess(allowed: 0);
        await using var app = await StartedAsync(access);
        using var http = Client(app);
        var response = http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        await access.Waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await app.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        using var answered = await response;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answered.StatusCode);
        Assert.Contains(LeveeErrors.Cancelled, await answered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    /// <summary>
    /// The Host's lookup of who the stream is for, waiting on the request's own token as a lookup reading a slow store does:
    /// as the stream opens, it's answered unavailable; at a recheck, the stream ends with no last event.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_streams_lookup_of_its_caller_under_way_ends_as_the_host_stops(int allowed)
    {
        var principal = new WaitingPrincipal(allowed);
        await using var app = await StartedAsync(new TestAccess(), principal.LookUpAsync);
        using var http = Client(app);
        var response = http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        await principal.Waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await app.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        using var answered = await response;
        var body = await answered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (allowed == 0)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answered.StatusCode);
            Assert.Contains(LeveeErrors.Cancelled, body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
            Assert.DoesNotContain("completed", body, StringComparison.Ordinal);
            Assert.DoesNotContain("error", body, StringComparison.Ordinal);
        }
    }

    /// <summary>Answers its first <c>allowed</c> lookups, then waits on each until the request's token is cancelled.</summary>
    private sealed class WaitingPrincipal(int allowed)
    {
        private int _asked;
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public async ValueTask<Principal?> LookUpAsync(HttpContext http)
        {
            if (Interlocked.Increment(ref _asked) > allowed)
            {
                _waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, http.RequestAborted);
            }
            return new Member("ada", "acme");
        }
    }

    /// <summary>
    /// The host stopping once the stream is open, before its first event is written: the write, under the stream's own
    /// ending, is answered as a stream still opening is, rather than failing the request, which the server logs.
    /// </summary>
    [Fact]
    public async Task A_stream_the_host_stops_before_its_first_event_is_answered_unavailable_with_no_failure_logged()
    {
        var access = new StoppingAccess();
        var logs = new Logs();
        await using var app = await StartedAsync(access, logs: logs);
        access.Stop = app.Lifetime.StopApplication;
        using var http = Client(app);

        using var answered = await http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answered.StatusCode);
        Assert.Contains(LeveeErrors.Cancelled, await answered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData(false, 503)]
    [InlineData(true, 200)]
    public async Task A_stream_cancelled_before_its_first_byte_is_answered_unavailable_only_while_its_client_is_there(bool clientGone, int status)
    {
        using var aborted = new CancellationTokenSource();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(aborted.Token);
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        http.Response.Body = new MemoryStream();
        // What the app set before the stream (a request's id) is kept, whatever answers.
        http.Response.Headers["X-Request-Id"] = "r1";
        await (clientGone ? aborted : ending).CancelAsync();

        await new LeveeEndpointRouteBuilderExtensions.Streamed(new Throwing(ending.Token), aborted.Token, ending.Token).ExecuteAsync(http);

        Assert.Equal(status, http.Response.StatusCode);
        Assert.Equal(clientGone ? 0 : 1, http.Response.Body.Length > 0 ? 1 : 0);
        Assert.Equal("r1", http.Response.Headers["X-Request-Id"]);
    }

    /// <summary>A stream's write, cancelled as its writer's is.</summary>
    private sealed class Throwing(CancellationToken ending) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            ending.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class StoppingAccess : IAccessPolicy
    {
        public Action? Stop { get; set; }

        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
        {
            Stop?.Invoke();
            return ValueTask.FromResult<Error?>(null);
        }
    }

    /// <summary>A grace period far past the tests' own wait, so only a request that ended lets the Host stop in time.</summary>
    private static async Task<WebApplication> StartedAsync(IAccessPolicy access, Func<HttpContext, ValueTask<Principal?>>? principal = null, Logs? logs = null)
    {
        var builder = WebApplication.CreateBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMinutes(10));
        builder.Services.AddSingleton(new Store())
            .AddSingleton(access)
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.SubscriptionRecheck = TimeSpan.FromMilliseconds(100));
        var app = builder.Build();
        app.MapLeveeOperations(principal ?? (_ => ValueTask.FromResult<Principal?>(new Member("ada", "acme"))));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static HttpClient Client(WebApplication app) =>
        new() { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };

    /// <summary>Allows its first <c>allowed</c> asks, then waits on each until it's cancelled, as a policy reading a slow store does.</summary>
    private sealed class WaitingAccess(int allowed) : IAccessPolicy
    {
        private int _asked;
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public async ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _asked) <= allowed)
            {
                return null;
            }
            _waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }
    }

    [Fact]
    public async Task A_quiet_stream_answers_its_status_as_it_opens()
    {
        using var opened = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        opened.CancelAfter(TimeSpan.FromSeconds(5));

        using var response = await _http.GetAsync(new Uri("/ops/probe.quiet/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, opened.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task A_subscription_streams_as_server_sent_events()
    {
        using var response = await _http.GetAsync(new Uri("/ops/probe.ticks/events?input=" + Uri.EscapeDataString("""{"count":2}"""), UriKind.Relative),
            TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("data: {\"number\":1}", body, StringComparison.Ordinal);
        Assert.Contains("data: {\"number\":2}", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_internal_operation_isnt_there_for_a_client()
    {
        using var response = await _http.PostAsync(new Uri("/ops/auth.sign_in", UriKind.Relative), new StringContent("""{"link":"x"}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_operation_runs_as_the_caller_the_host_looked_up()
    {
        using var ok = await _http.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), new StringContent("""{"text":"hi"}"""),
            TestContext.Current.CancellationToken);
        _http.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await _http.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), new StringContent("""{"text":"hi"}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal("""{"said":"hi"}""", await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}

/// <summary>Written by a converter that never writes the same twice: a write's wire is what it was written as, once.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StampJson))]
[ValueObject(typeof(int))]
public sealed record Stamp(int Value);

public sealed class StampJson : System.Text.Json.Serialization.JsonConverter<Stamp>
{
    private static int _written;

    public override Stamp Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetInt32());

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Stamp value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteNumberValue(Interlocked.Increment(ref _written));
}

public sealed record Stamped(Stamp Stamp);

[Operation("probe.stamp", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record StampIt(string Tenant, string Name) : IOperation<Stamped>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StampItHandler : IOperationHandler<StampIt, Stamped>
{
    public Task<Result<Stamped>> HandleAsync(StampIt operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Stamped>>(new Stamped(new Stamp(0)));
}
