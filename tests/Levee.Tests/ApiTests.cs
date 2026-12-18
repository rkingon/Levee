using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed record CountBody(string Name);

public sealed record TokenBody(string Name);

/// <summary>A body of the route's own that holds itself, as a tree does.</summary>
public sealed record Branch(string Name, IReadOnlyList<Branch> Branches);

public sealed record Loose(string Name);

/// <summary>A body that validates in its constructor, as a value object's converter does.</summary>
public sealed record Titled
{
    public Titled(string name) => Name = name.Length > 0 ? name : throw new ArgumentException("A name is required.", nameof(name));

    public string Name { get; }
}

/// <summary>An app's public API on the dispatcher: routes it designs, each answered by the operation its handler returns.</summary>
[Collection(nameof(KeptJson))]
public sealed class ApiTests : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly HttpClient _http;

    public ApiTests() : this(throwOnBadRequest: false)
    {
    }

    private ApiTests(bool throwOnBadRequest)
    {
        _app = Host(throwOnBadRequest, api =>
        {
            api.MapPost("/tenants/{tenant}/counts", (string tenant, LeveeBody<CountBody> body) => new Count(tenant, body.Value.Name));
            api.MapGet("/echo", (string text, int times) => new Echo(string.Concat(Enumerable.Repeat(text, times))));
            api.MapPost("/tenants/{tenant}/tokens", (string tenant, LeveeBody<TokenBody> body) => new IssueToken(tenant, body.Value.Name))
                .Created((IssuedToken issued, HttpRequest request) => $"{request.Path}/{issued.Name}");
            api.MapPost("/refusals", () => new Refuse()).Translates("probe.refused", "probe.no_longer");
            api.MapPost("/refusals/plain", () => new Refuse());
            api.MapGet("/odd", () => new Odd());
            api.MapGet("/maybe", () => new MaybeSaid());
            api.MapPost("/tenants/{tenant}/kept", (string tenant) => Task.FromResult(new WriteOnce(tenant)));
            api.MapPost("/remembered", (LeveeBody<Remember> body) => body.Value);
            api.MapGet("/registrants", (string surname) => new FindRegistrant(surname, "any"));
            api.MapPost("/quotes", (LeveeBody<PriceQuote> body) => body.Value);
            api.MapPost("/quotes/fees", (LeveeBody<QuoteBody> body) => new Echo(body.Value.Fee.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            api.MapPost("/trees", (LeveeBody<Branch> body) => new Echo(body.Value.Name));
            api.MapGet("/health", () => "ok");
            api.MapPost("/strict", (LeveeBody<Titled> body) => new Echo(body.Value.Name));
            api.MapPost("/tenants/{tenant}/places", (string tenant, LeveeBody<CountBody> body) => new Place(tenant, body.Value.Name))
                .Created((Placed placed, HttpRequest request) => $"{request.Path}/{placed.Ref}");
            // A filter of the app's own that answers instead: a rate limit.
            api.MapPost("/limited", () => new Refuse()).AddEndpointFilter((_, _) => ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status429TooManyRequests)));
        });
        _http = _app.GetTestClient();
        _http.DefaultRequestHeaders.Authorization = new("Bearer", "ada");
    }

    internal static WebApplication Host(bool throwOnBadRequest, Action<RouteGroupBuilder> routes, Action<IServiceCollection>? more = null, bool start = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration)
            .Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = throwOnBadRequest)
            .AddLeveeOpenApi("public");
        if (more is null)
        {
            builder.Services.AddSingleton<IAccessPolicy, TestAccess>();
        }
        else
        {
            more(builder.Services);
        }
        var app = builder.Build();
        Principal? Caller(HttpContext http) => http.Request.Headers.Authorization.ToString() == "Bearer ada" ? new Member("ada", "acme") : null;
        app.MapLeveeOperations(Caller);
        routes(app.MapLeveeApi("/v1", Caller, "public"));
        // Another route that names the document as its group, outside the API's group: never in its document.
        app.MapGet("/elsewhere", () => "x").WithGroupName("public");
        app.MapPost("/loose", (Loose loose) => loose.Name);
        app.MapOpenApi();
        if (start)
        {
            app.StartAsync().GetAwaiter().GetResult();
        }
        return app;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseMessage Response)> Send(HttpMethod method, string path, string? body = null,
        params string[] keys)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        foreach (var key in keys)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        var response = await _http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text), response);
    }

    private static string Name() => $"n{Guid.NewGuid():N}";

    [Fact]
    public async Task A_route_sends_the_operation_its_handler_returns_and_answers_its_result()
    {
        var name = Name();

        var (status, body, _) = await Send(HttpMethod.Post, "/v1/tenants/acme/counts", $$"""{"name":"{{name}}"}""");

        Assert.Equal((HttpStatusCode.OK, 1), (status, body!.GetValue<int>()));
        Assert.Equal(1, Counted.Runs[name]);
    }

    [Fact]
    public async Task A_write_sent_again_with_its_key_answers_the_first_result_and_writes_once()
    {
        var name = Name();

        var first = await Send(HttpMethod.Post, "/v1/tenants/acme/counts", $$"""{"name":"{{name}}"}""", "key-1");
        var again = await Send(HttpMethod.Post, "/v1/tenants/acme/counts", $$"""{"name":"{{name}}"}""", "key-1");

        Assert.Equal((1, 1), (first.Body!.GetValue<int>(), again.Body!.GetValue<int>()));
        Assert.Equal(1, Counted.Runs[name]);
    }

    [Fact]
    public async Task A_key_sent_twice_in_one_request_is_refused_and_nothing_is_written()
    {
        var name = Name();

        var (status, body, _) = await Send(HttpMethod.Post, "/v1/tenants/acme/counts", $$"""{"name":"{{name}}"}""", "key-1", "key-2");

        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.InvalidIdempotencyKey), (status, body!["code"]!.GetValue<string>()));
        Assert.False(Counted.Runs.ContainsKey(name));
    }

    [Fact]
    public async Task Created_answers_201_with_its_location_and_a_secret_answer_isnt_replayed()
    {
        var first = await Send(HttpMethod.Post, "/v1/tenants/acme/tokens", """{"name":"ci"}""", "key-1");
        var again = await Send(HttpMethod.Post, "/v1/tenants/acme/tokens", """{"name":"ci"}""", "key-1");

        Assert.Equal((HttpStatusCode.Created, "/v1/tenants/acme/tokens/ci", "token-ci"),
            (first.Status, first.Response.Headers.Location?.ToString(), first.Body!["token"]!.GetValue<string>()));
        Assert.Equal((HttpStatusCode.Conflict, LeveeErrors.IdempotencyReplayed), (again.Status, again.Body!["code"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_translated_code_is_answered_as_the_route_keeps_it_with_its_kind()
    {
        var (status, body, _) = await Send(HttpMethod.Post, "/v1/refusals");

        Assert.Equal((HttpStatusCode.BadRequest, "probe.no_longer", "validation"),
            (status, body!["code"]!.GetValue<string>(), body["kind"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_code_the_operation_doesnt_declare_still_reaches_the_caller()
    {
        var (status, body, _) = await Send(HttpMethod.Get, "/v1/odd");

        Assert.Equal((HttpStatusCode.Conflict, "probe.odd"), (status, body!["code"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_null_answer_is_jsons_null()
    {
        using var response = await _http.GetAsync(new Uri("/v1/maybe", UriKind.Relative), Ct);

        Assert.Equal("null", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_keyed_answer_is_written_once()
    {
        var before = KeptJson.Count;

        var (status, body, _) = await Send(HttpMethod.Post, "/v1/tenants/acme/kept", keys: "key-1");

        Assert.Equal((HttpStatusCode.OK, 1), (status, body!.GetValue<int>()));
        Assert.Equal(1, KeptJson.Count - before);
    }

    [Fact]
    public async Task A_get_is_the_callers_own_and_no_shared_cache_keeps_it()
    {
        var (status, body, response) = await Send(HttpMethod.Get, "/v1/echo?text=hi&times=2");

        Assert.Equal((HttpStatusCode.OK, "hihi"), (status, body!["said"]!.GetValue<string>()));
        Assert.True(response.Headers.CacheControl!.Private);
    }

    [Fact]
    public async Task A_caller_the_host_doesnt_know_is_unauthenticated()
    {
        _http.DefaultRequestHeaders.Authorization = null;

        var (status, body, _) = await Send(HttpMethod.Get, "/v1/echo?text=hi&times=1");

        Assert.Equal((HttpStatusCode.Unauthorized, LeveeErrors.Unauthenticated), (status, body!["code"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_caller_is_known_before_anything_of_the_request_is_read()
    {
        _http.DefaultRequestHeaders.Authorization = null;

        var (status, body, _) = await Send(HttpMethod.Post, "/v1/tenants/acme/counts", "not json");

        Assert.Equal((HttpStatusCode.Unauthorized, LeveeErrors.Unauthenticated), (status, body!["code"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(false, "/v1/echo?text=hi&times=maybe")]
    [InlineData(true, "/v1/echo?text=hi&times=maybe")]
    [InlineData(false, "/v1/echo?times=1")]
    [InlineData(true, "/v1/echo?times=1")]
    public async Task A_query_that_isnt_the_routes_is_input_invalid_whether_or_not_the_host_throws(bool throwOnBadRequest, string path)
    {
        await using var api = new ApiTests(throwOnBadRequest);

        var (status, body, response) = await api.Send(HttpMethod.Get, path);

        Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json", LeveeErrors.InvalidInput),
            (status, response.Content.Headers.ContentType?.MediaType, body!["code"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(false, """{"name":""")]
    [InlineData(true, """{"name":""")]
    [InlineData(false, "")]
    [InlineData(false, """{"name":"x","extra":1}""")]
    [InlineData(false, "null")]
    public async Task A_body_that_isnt_the_routes_is_input_invalid_and_nothing_is_sent(bool throwOnBadRequest, string body)
    {
        await using var api = new ApiTests(throwOnBadRequest);
        var store = api._app.Services.GetRequiredService<Store>();

        var (status, problem, response) = await api.Send(HttpMethod.Post, "/v1/tenants/acme/counts", body);

        Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json", LeveeErrors.InvalidInput),
            (status, response.Content.Headers.ContentType?.MediaType, problem!["code"]!.GetValue<string>()));
        Assert.Empty(store.Begun);
    }

    [Fact]
    public async Task A_body_its_own_constructor_refuses_is_input_invalid_with_why()
    {
        var (status, body, _) = await Send(HttpMethod.Post, "/v1/strict", """{"name":""}""");

        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.InvalidInput), (status, body!["code"]!.GetValue<string>()));
        Assert.Contains("A name is required.", body["detail"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_filter_of_the_apps_own_answers_instead_and_nothing_is_sent()
    {
        var store = _app.Services.GetRequiredService<Store>();

        var (status, _, _) = await Send(HttpMethod.Post, "/v1/limited");

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Empty(store.Begun);
    }

    [Fact]
    public async Task A_kept_answer_with_a_member_retired_since_replays_with_its_location()
    {
        var store = _app.Services.GetRequiredService<Store>();
        var name = Name();
        var first = await Send(HttpMethod.Post, "/v1/tenants/acme/places", $$"""{"name":"{{name}}"}""", "key-place");
        var key = store.Keys.Single(k => k.Key.EndsWith("/key-place", StringComparison.Ordinal));
        store.Keys[key.Key] = (key.Value.Hash, $$"""{"name":"{{name}}","ref":"r-{{name}}","copies":1,"rush":true}""");

        var again = await Send(HttpMethod.Post, "/v1/tenants/acme/places", $$"""{"name":"{{name}}"}""", "key-place");

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (first.Status, again.Status));
        Assert.Equal(first.Response.Headers.Location, again.Response.Headers.Location);
    }

    [Fact]
    public async Task An_input_its_route_couldnt_write_is_told_and_ended_as_a_typed_send_is()
    {
        var outcomes = new Outcomes();
        var dispatcher = DispatcherTests.Services(new Store(), outcomes).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendBoundAsync(new EchoSerial(default), new Member("ada", "acme", Admin: true), null, new HttpArrival("/v1/serials", "POST"), Ct);

        Assert.Equal(ErrorKind.Internal, result.Error!.Kind);
        Assert.Single(outcomes.Seen);
    }

    /// <summary>A body is held to its schema at every depth before its route runs, whatever of it reaches the operation the route sends.</summary>
    [Fact]
    public async Task A_bodys_null_where_its_schema_takes_none_is_refused_before_the_route_runs()
    {
        var (refused, problem, _) = await Send(HttpMethod.Post, "/v1/trees", """{"name":"ok","branches":[null]}""");
        var (taken, _, _) = await Send(HttpMethod.Post, "/v1/trees", """{"name":"ok","branches":[]}""");

        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Equal(LeveeErrors.InvalidInput, problem!["code"]!.GetValue<string>());
        Assert.Contains("$.branches[0]", problem.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, taken);
        var document = await Document();
        var tree = Resolved(document, Operation(document, "/v1/trees", "post")["requestBody"]!["content"]!["application/json"]!["schema"])!;
        Assert.DoesNotContain("null", tree["properties"]!["branches"]!["items"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_route_of_the_hosts_own_keeps_its_own_json()
    {
        using var response = await _http.PostAsync(new Uri("/loose", UriKind.Relative),
            new StringContent("""{"name":"x","extra":1}""", Encoding.UTF8, "application/json"), Ct);

        Assert.Equal((HttpStatusCode.OK, "x"), (response.StatusCode, await response.Content.ReadAsStringAsync(Ct)));
    }

    private static readonly byte[] HookSecret = "whsec-acme"u8.ToArray();

    private static string Signed(string body) => Convert.ToHexStringLower(HMACSHA256.HashData(HookSecret, Encoding.UTF8.GetBytes(body)));

    /// <summary>A vendor's webhook: its caller is the signature, verified over the bytes the route then reads.</summary>
    private static async ValueTask<Principal?> Hook(HttpContext http)
    {
        var body = await http.Request.LeveeRawBodyAsync(64, http.RequestAborted);
        var expected = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(HMACSHA256.HashData(HookSecret, body.Span)));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(http.Request.Headers["Webhook-Signature"].ToString()))
            ? new Member("connection/acme", "acme")
            : null;
    }

    /// <summary>
    /// The same webhook in both shapes: in MapLeveeApi's group, and hand-written, answering 413 itself. <paramref name="observed"/>:
    /// on a Host that registers Levee's own authentication, whose mapping reads a view of the request.
    /// </summary>
    private static async Task<WebApplication> Hooked(bool observed = false)
    {
        var app = Host(false, _ => { }, observed ? s =>
        {
            s.AddSingleton<IAccessPolicy, TestAccess>();
            LeveeEvidence.Observe(s.AddAuthentication().Services, EvidenceComposed.Development);
        } : null, start: false);
        app.MapLeveeApi("/hooks", Hook, "public").MapPost("/{tenant}/counts", (string tenant, LeveeBody<CountBody> body) => new Count(tenant, body.Value.Name));
        app.MapPost("/hand/{tenant}/counts", async (string tenant, HttpContext http, Dispatcher dispatcher) =>
        {
            Principal? caller;
            ReadOnlyMemory<byte> body;
            try
            {
                caller = await Hook(http);
                body = await http.Request.LeveeRawBodyAsync(64, http.RequestAborted);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.Problem(e.Message, statusCode: e.StatusCode);
            }
            if (caller is null)
            {
                return LeveeProblems.Result(Error.Unauthenticated("Sign in first."), http);
            }
            var count = JsonSerializer.Deserialize<CountBody>(body.Span, JsonSerializerOptions.Web)!;
            var counted = await dispatcher.SendAsync(new Count(tenant, count.Name), caller, http.RequestAborted);
            return counted.IsSuccess ? Results.Json(counted.Value) : LeveeProblems.Result(counted.Error, http);
        });
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>A body sent with no length up front, as a chunked one is.</summary>
    private sealed class Chunked(string text) : HttpContent
    {
        private readonly byte[] _bytes = Encoding.UTF8.GetBytes(text);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseMessage Response)> Deliver(HttpClient http, string path, string body,
        string? signature = null, bool chunked = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Content = chunked ? new Chunked(body) : new StringContent(body, Encoding.UTF8);
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("Webhook-Signature", signature ?? Signed(body));
        var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text), response);
    }

    [Theory]
    [InlineData("/hooks/acme/counts", false)]
    [InlineData("/hand/acme/counts", false)]
    // The mapping reads the body through its view of the request: what it buffered is the route's to bind.
    [InlineData("/hooks/acme/counts", true)]
    public async Task A_webhooks_caller_verifies_the_bytes_its_route_reads(string path, bool observed)
    {
        await using var app = await Hooked(observed);
        using var http = app.GetTestClient();
        var name = Name();

        var (status, body, _) = await Deliver(http, path, $$"""{"name":"{{name}}"}""", chunked: true);

        Assert.Equal((HttpStatusCode.OK, 1), (status, body!.GetValue<int>()));
        Assert.Equal(1, Counted.Runs[name]);
    }

    [Fact]
    public async Task A_webhooks_body_is_bound_strictly_from_the_bytes_it_signed()
    {
        await using var app = await Hooked();
        using var http = app.GetTestClient();
        var store = app.Services.GetRequiredService<Store>();

        var (status, body, _) = await Deliver(http, "/hooks/acme/counts", """{"name":"x","extra":1}""");

        Assert.Equal((HttpStatusCode.BadRequest, LeveeErrors.InvalidInput), (status, body!["code"]!.GetValue<string>()));
        Assert.Empty(store.Begun);
    }

    [Theory]
    [InlineData("/hooks/acme/counts")]
    [InlineData("/hand/acme/counts")]
    public async Task A_webhook_whose_signature_doesnt_verify_is_unauthenticated_and_nothing_is_sent(string path)
    {
        await using var app = await Hooked();
        using var http = app.GetTestClient();
        var store = app.Services.GetRequiredService<Store>();

        var (status, body, _) = await Deliver(http, path, """{"name":"x"}""", Signed("""{"name":"y"}"""));

        Assert.Equal((HttpStatusCode.Unauthorized, LeveeErrors.Unauthenticated), (status, body!["code"]!.GetValue<string>()));
        Assert.Empty(store.Begun);
    }

    [Theory]
    [InlineData("/hooks/acme/counts", true)]
    [InlineData("/hooks/acme/counts", false)]
    [InlineData("/hand/acme/counts", true)]
    [InlineData("/hand/acme/counts", false)]
    public async Task A_webhooks_body_over_its_cap_is_413_and_nothing_is_sent(string path, bool chunked)
    {
        await using var app = await Hooked();
        using var http = app.GetTestClient();
        var store = app.Services.GetRequiredService<Store>();

        var (status, _, response) = await Deliver(http, path, $$"""{"name":"{{new string('x', 100)}}"}""", chunked: chunked);

        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "application/problem+json"), (status, response.Content.Headers.ContentType?.MediaType));
        Assert.Empty(store.Begun);
    }

    [Fact]
    public async Task A_413_in_the_apis_group_is_its_problem()
    {
        await using var app = await Hooked();
        using var http = app.GetTestClient();

        var (_, body, _) = await Deliver(http, "/hooks/acme/counts", $$"""{"name":"{{new string('x', 100)}}"}""", chunked: true);

        Assert.Equal((413, LeveeErrors.InvalidInput, "validation"),
            (body!["status"]!.GetValue<int>(), body["code"]!.GetValue<string>(), body["kind"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_body_is_read_once_and_a_later_cap_holds_what_was_kept()
    {
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(new byte[100]);

        var first = await http.Request.LeveeRawBodyAsync(200, Ct);
        var again = await http.Request.LeveeRawBodyAsync(100, Ct);
        var e = await Assert.ThrowsAsync<BadHttpRequestException>(async () => await http.Request.LeveeRawBodyAsync(99, Ct));

        Assert.Equal((100, true), (first.Length, first.Equals(again)));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, e.StatusCode);
    }

    private async Task<JsonNode> Document()
    {
        using var response = await _http.GetAsync(new Uri("/openapi/public.json", UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!;
    }

    private static JsonNode Operation(JsonNode document, string path, string method) => document["paths"]![path]![method]!;

    /// <summary>A schema with its <c>$ref</c>s followed from the document, as a client reads it.</summary>
    private static JsonNode? Resolved(JsonNode document, JsonNode? schema, int depth = 0)
    {
        if (schema is JsonObject o && o["$ref"] is JsonValue pointer)
        {
            var at = (JsonNode?)document;
            foreach (var part in pointer.GetValue<string>().TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                at = at?[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
            }
            Assert.NotNull(at);
            return depth > 3 ? at : Resolved(document, at, depth + 1);
        }
        return schema;
    }

    [Fact]
    public async Task The_document_shows_the_apis_routes_and_nothing_else()
    {
        var document = await Document();

        Assert.Equal(["/v1/echo", "/v1/health", "/v1/limited", "/v1/maybe", "/v1/odd", "/v1/quotes", "/v1/quotes/fees", "/v1/refusals", "/v1/refusals/plain", "/v1/registrants", "/v1/remembered",
            "/v1/strict", "/v1/tenants/{tenant}/counts", "/v1/tenants/{tenant}/kept", "/v1/tenants/{tenant}/places", "/v1/tenants/{tenant}/tokens", "/v1/trees"], document["paths"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        // An operation record is what a route sends, never what a client does: no shape of one is left in the document.
        Assert.Equal(["Levee.Tests.Branch", "levee.problem"], document["components"]!["schemas"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_route_is_documented_as_its_operation()
    {
        var document = await Document();
        var counts = Operation(document, "/v1/tenants/{tenant}/counts", "post");

        Assert.Equal(("probe.count", "member", "write"), (counts["x-levee-operation"]!.GetValue<string>(), counts["x-levee-access"]!.GetValue<string>(),
            counts["x-levee-effects"]!.GetValue<string>()));
        Assert.Equal("Act as a member of your tenant.", counts["x-levee-access-description"]!.GetValue<string>());
        var key = counts["parameters"]!.AsArray().Single(p => p!["name"]!.GetValue<string>() == "Idempotency-Key")!;
        Assert.Equal(("header", false), (key["in"]!.GetValue<string>(), key["required"]?.GetValue<bool>() ?? false));
        Assert.Contains(counts["parameters"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "tenant" && p["in"]!.GetValue<string>() == "path");
        Assert.DoesNotContain(counts["parameters"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "body");
        Assert.Equal("integer", Resolved(document, counts["responses"]!["200"]!["content"]!["application/json"]!["schema"])!["type"]!.GetValue<string>());
        Assert.NotNull(counts["responses"]!["default"]!["content"]!["application/problem+json"]);
        Assert.NotNull(counts["responses"]!["default"]!["headers"]!["Retry-After"]);
        var echo = Operation(document, "/v1/echo", "get");
        Assert.Equal("Says it back.", echo["summary"]!.GetValue<string>());
        Assert.DoesNotContain(echo["parameters"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "Idempotency-Key");
    }

    [Fact]
    public async Task The_body_and_the_answer_are_the_wires_own_schemas()
    {
        var document = await Document();

        var counts = Operation(document, "/v1/tenants/{tenant}/counts", "post");
        var body = Resolved(document, counts["requestBody"]!["content"]!["application/json"]!["schema"])!;
        Assert.Equal(["name"], body["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.False(body["additionalProperties"]?.GetValue<bool>() ?? true);
        // An input's secret is sent and never shown; an answer's is shown once.
        var remembered = Resolved(document, Operation(document, "/v1/remembered", "post")["requestBody"]!["content"]!["application/json"]!["schema"])!;
        Assert.True(remembered["properties"]!["pin"]!["writeOnly"]!.GetValue<bool>());
        var token = Resolved(document, Operation(document, "/v1/tenants/{tenant}/tokens", "post")["responses"]!["201"]!["content"]!["application/json"]!["schema"])!;
        Assert.Null(token["properties"]!["token"]!["writeOnly"]);
        Assert.NotNull(Operation(document, "/v1/tenants/{tenant}/tokens", "post")["responses"]!["201"]!["headers"]!["Location"]);
    }

    [Fact]
    public async Task A_result_its_contract_lets_be_null_is_shown_as_one()
    {
        var document = await Document();

        var maybe = Resolved(document, Operation(document, "/v1/maybe", "get")["responses"]!["200"]!["content"]!["application/json"]!["schema"])!;
        Assert.Equal(["null", "string"], maybe["type"]!.AsArray().Select(t => t!.GetValue<string>()).Order(StringComparer.Ordinal));
        var echo = Resolved(document, Operation(document, "/v1/echo", "get")["responses"]!["200"]!["content"]!["application/json"]!["schema"])!;
        Assert.Equal("string", echo["properties"]!["said"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_numbers_unit_is_documented_on_the_body_and_the_answer()
    {
        var document = await Document();
        var quotes = Operation(document, "/v1/quotes", "post");

        var body = Resolved(document, quotes["requestBody"]!["content"]!["application/json"]!["schema"])!["properties"]!;
        Assert.Equal("USD", body["amount"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Equal("percent", body["rate"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Equal("month", body["terms"]!["items"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Equal("cent", body["prices"]!["items"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Null(body["count"]![LeveeJson.UnitKeyword]);
        var answer = Resolved(document, quotes["responses"]!["200"]!["content"]!["application/json"]!["schema"])!["properties"]!;
        Assert.Equal("USD", answer["total"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Equal("cent", answer["fee"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        var fees = Resolved(document, Operation(document, "/v1/quotes/fees", "post")["requestBody"]!["content"]!["application/json"]!["schema"])!["properties"]!;
        Assert.Equal("cent", fees["fee"]![LeveeJson.UnitKeyword]!.GetValue<string>());
        Assert.Null(fees["blank"]![LeveeJson.UnitKeyword]);
    }

    [Fact]
    public async Task Members_are_described_by_the_vocabulary_and_value_objects_as_their_scalar()
    {
        var document = await Document();

        var registrants = Resolved(document, Operation(document, "/v1/registrants", "get")["responses"]!["200"]!["content"]!["application/json"]!["schema"])!;
        var registrant = Resolved(document, registrants["items"])!;
        Assert.Equal("Date of birth, YYYY-MM-DD.", registrant["properties"]!["date_of_birth"]!["description"]!.GetValue<string>());
        var postcode = registrant["properties"]!["postcode"]!;
        Assert.Contains("string", postcode["type"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal("A five-digit zip.", postcode["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_codes_a_route_answers_are_listed_its_translations_in_place_of_what_they_translate()
    {
        var document = await Document();

        var codes = Operation(document, "/v1/refusals", "post")["x-levee-codes"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        Assert.Contains("probe.no_longer", codes);
        Assert.DoesNotContain("probe.refused", codes);
        Assert.Contains(LeveeErrors.InvalidInput, codes);
        Assert.Contains("probe.refused", Operation(document, "/v1/refusals/plain", "post")["x-levee-codes"]!.AsArray().Select(c => c!.GetValue<string>()));
    }

    [Fact]
    public async Task A_body_that_holds_itself_resolves_from_the_finished_document()
    {
        var document = await Document();

        var tree = Resolved(document, Operation(document, "/v1/trees", "post")["requestBody"]!["content"]!["application/json"]!["schema"])!;
        var branch = Resolved(document, tree["properties"]!["branches"]!["items"])!;
        Assert.Equal("string", branch["properties"]!["name"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_document_is_made_without_the_dispatcher_or_an_access_policy()
    {
        await using var app = Host(false, api => api.MapGet("/echo", (string text) => new Echo(text)), more: _ => { });
        using var http = app.GetTestClient();

        using var response = await http.GetAsync(new Uri("/openapi/public.json", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static TheoryData<string, Action<RouteGroupBuilder>> Refused => new()
    {
        { "which writes, on a method a browser", api => api.MapGet("/counts", () => new Count("acme", "x")) },
        { "a subscription", api => api.MapGet("/ticks", () => new Ticks(1)) },
        { "only a route the dispatcher answers", api => api.MapGet("/health", () => "ok").Created((string s, HttpRequest _) => s) },
        { "translates probe.refused twice", api => api.MapPost("/refusals", () => new Refuse()).Translates("probe.refused", "a").Translates("probe.refused", "b") },
        { "is answered Created from a String", api => api.MapPost("/counts", () => new Count("acme", "x")).Created((string s, HttpRequest _) => s) },
        { "reads its body with ASP.NET Core's own binding", api => api.MapPost("/counts", (CountBody body) => new Count("acme", body.Name)) },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_route_the_dispatcher_cant_answer_is_refused_as_its_routes_are_built(string message, Action<RouteGroupBuilder> routes)
    {
        await using var app = Host(false, routes, start: false);

        var e = Assert.Throws<InvalidOperationException>(() => Built(app));

        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    // Built as routing first needs them: the first request, or the document.
    private static List<Endpoint> Built(IEndpointRouteBuilder app) => [.. app.DataSources.SelectMany(d => d.Endpoints)];

    [Fact]
    public async Task Created_outside_the_apis_group_is_refused()
    {
        await using var app = Host(false, _ => { }, start: false);
        app.MapPost("/outside", () => new Count("acme", "x")).Created((int n, HttpRequest _) => $"/{n}");

        var e = Assert.Throws<InvalidOperationException>(() => Built(app));

        Assert.Contains("only a route the dispatcher answers", e.Message, StringComparison.Ordinal);
    }
}
