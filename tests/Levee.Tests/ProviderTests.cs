using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

[Provider("vendor", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class Vendor(ProviderClient<Vendor> vendor)
{
    [ProviderAction("lookup", SafeToRepeat = true)]
    public Task<Result<Quote>> LookupAsync(string part, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get($"parts/{Uri.EscapeDataString(part)}").WithQuery("currency", "usd & eur"), ct);

    [ProviderAction("order")]
    public Task<Result<Order>> OrderAsync(OrderRequest request, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("orders", request).WithHeader("Idempotency-Key", "k1"), ct);

    [ProviderAction("find", SafeToRepeat = true)]
    public Task<Result<Quote?>> FindAsync(string part, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get($"parts/{part}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<Quote>().Map<Quote?>(q => q),
            HttpStatusCode.NotFound => Result<Quote?>.Success(null),
            HttpStatusCode.UnprocessableEntity => reply.Read<Refusal>().Bind<Quote?>(r => Error.Validation("part.refused", r.Message)),
            _ => reply.Unexpected(),
        }, ct);

    [ProviderAction("create")]
    public Task<Result<string>> CreateAsync(CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Post("carts"), reply =>
            reply.Status == HttpStatusCode.Created && reply.Header("Location") is { } at ? Result<string>.Success(at) : reply.Unexpected("no cart"), ct);

    [ProviderAction("forget")]
    public Task<Result<Unit>> ForgetAsync(string id, CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Delete($"orders/{id}"), ct);

    /// <summary>A send in a local function is its member's: the compiler names the method it's written in.</summary>
    [ProviderAction("later", SafeToRepeat = true)]
    public Task<Result<Quote>> LaterAsync(CancellationToken ct)
    {
        Task<Result<Quote>> Send() => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/later"), ct);
        return Send();
    }

    public Task<Result<Quote>> UndeclaredAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), ct);

    [ProviderAction("faulty", SafeToRepeat = true)]
    public Task<Result<Quote>> FaultyAsync(CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), _ => throw new IOException("the read's own bug"), ct);
}

internal sealed record Quote(string PartNumber, decimal Price);

internal sealed record OrderRequest(string PartNumber, int Quantity, [property: Personal] string Email, [property: Secret] string CardNumber);

internal sealed record Order(string Id, [property: Personal] string Email, int? Eta);

internal sealed record Refusal(string Message);

[Provider("nameless")]
internal sealed class Overloaded(ProviderClient<Overloaded> client)
{
    [ProviderAction("a")]
    public Task<Result<Unit>> GoAsync(CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get("a"), ct);

    [ProviderAction("b")]
    public Task<Result<Unit>> GoAsync(int times, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get($"b/{times}"), ct);
}

internal sealed class Unnamed;

/// <summary>A vendor over the wire, answering in turn; the last answer repeats.</summary>
internal sealed class Transport : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _last;

    public ConcurrentQueue<(HttpMethod Method, Uri Uri, string? Body, string? Key, string? Auth)> Sent { get; } = new();

    public Transport Then(HttpStatusCode status, string? json = null, Action<HttpResponseMessage>? with = null) => Then((_, _) =>
    {
        var response = new HttpResponseMessage(status);
        if (json is not null)
        {
            response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        with?.Invoke(response);
        return Task.FromResult(response);
    });

    public Transport Then(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    public Transport Throws(Exception exception) => Then((_, _) => Task.FromException<HttpResponseMessage>(exception));

    public Transport Hangs() => Then(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Enqueue((request.Method, request.RequestUri!, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null, request.Headers.Authorization?.ToString()));
        var answer = _answers.TryDequeue(out var next) ? _last = next : _last ?? throw new InvalidOperationException("No answer.");
        return await answer(request, cancellationToken);
    }
}

/// <summary>A body that breaks off as it's read.</summary>
internal sealed class BrokenBody : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => throw new IOException("connection reset");

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

internal sealed class Auth : DelegatingHandler
{
    private int _attempts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", $"token-{Interlocked.Increment(ref _attempts)}");
        return base.SendAsync(request, cancellationToken);
    }
}

internal sealed class Logs : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(Logs logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}

public sealed class ProviderTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Services(Action<ProviderOptions>? options = null, Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        var builder = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).ConfigurePrimaryHttpMessageHandler(() => _transport);
        client?.Invoke(builder);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private Vendor Vendor(Action<ProviderOptions>? options = null, Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? more = null) =>
        Services(options, client, more).GetRequiredService<Vendor>();

    private static readonly OrderRequest Ordered = new("p-1", 2, "ada@example.com", "4242424242424242");

    [Fact]
    public async Task An_action_sends_under_the_base_address_in_the_vendors_naming_and_reads_its_record()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null,"added_later":true}""");

        var order = await Vendor().OrderAsync(Ordered, Ct);

        Assert.Equal(new Order("o-1", "ada@example.com", null), order.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://vendor.test/v1/orders", "k1"), (sent.Method, sent.Uri.ToString(), sent.Key));
        Assert.Equal("""{"part_number":"p-1","quantity":2,"email":"ada@example.com","card_number":"4242424242424242"}""", sent.Body);
    }

    [Fact]
    public async Task A_path_and_its_query_are_escaped_under_the_base_address()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"a/b","price":1.5}""");

        var quote = await Vendor().LookupAsync("a/b", Ct);

        Assert.Equal(new Quote("a/b", 1.5m), quote.Value);
        Assert.Equal("https://vendor.test/v1/parts/a%2Fb?currency=usd%20%26%20eur", Assert.Single(_transport.Sent).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("""{"price":1.5}""", "a required member missing")]
    [InlineData("""{"part_number":null,"price":1.5}""", "null where the record has none")]
    [InlineData("""{"part_number":"p","price":"1.5"}""", "a number as a string")]
    [InlineData("""{"part_number":"p","part_number":"q","price":1.5}""", "a member twice")]
    [InlineData("<html>maintenance</html>", "what isn't JSON")]
    [InlineData("null", "null")]
    public async Task An_answer_that_isnt_its_record_is_unexpected_and_repeating_it_cant_help(string body, string _)
    {
        _transport.Then(HttpStatusCode.OK, body);

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_status_the_action_doesnt_read_is_unexpected()
    {
        _transport.Then(HttpStatusCode.Unauthorized, """{"message":"bad key"}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, quote.Error!.Code);
        Assert.Contains("401", quote.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad key", quote.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_action_reads_its_own_statuses_into_the_vendors_records()
    {
        _transport.Then(HttpStatusCode.NotFound).Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""").Then(HttpStatusCode.Conflict);
        var vendor = Vendor();

        var none = await vendor.FindAsync("p", Ct);
        var refused = await vendor.FindAsync("p", Ct);
        var other = await vendor.FindAsync("p", Ct);

        Assert.Null(none.Value);
        Assert.Equal(("part.refused", "discontinued"), (refused.Error!.Code, refused.Error.Message));
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, other.Error!.Code);
    }

    [Fact]
    public async Task An_action_reads_a_header_and_a_bodiless_answer()
    {
        _transport.Then(HttpStatusCode.Created, with: r => r.Headers.Location = new Uri("https://vendor.test/v1/carts/9")).Then(HttpStatusCode.NoContent);
        var vendor = Vendor();

        var cart = await vendor.CreateAsync(Ct);
        var forgotten = await vendor.ForgetAsync("o-1", Ct);

        Assert.Equal("https://vendor.test/v1/carts/9", cart.Value);
        Assert.Equal(Unit.Value, forgotten.Value);
        Assert.Equal([null, null], _transport.Sent.Select(s => s.Body));
    }

    [Fact]
    public async Task An_action_safe_to_repeat_is_sent_again_after_a_transient_failure()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Throws(new HttpRequestException(HttpRequestError.ResponseEnded))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody() }))
            .Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_action_safe_to_repeat_that_keeps_failing_is_unavailable_after_its_retries()
    {
        _transport.Then(HttpStatusCode.BadGateway);

        var quote = await Vendor(o => o.Retries = 2).LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable, true), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Equal(3, _transport.Sent.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task An_action_not_safe_to_repeat_is_sent_once_and_its_5xx_leaves_its_outcome_unknown(HttpStatusCode status)
    {
        _transport.Then(status);

        var order = await Vendor().OrderAsync(Ordered, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderOutcomeUnknown, false), (order.Error!.Kind, order.Error.Code, order.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_action_not_safe_to_repeat_whose_answer_broke_off_leaves_its_outcome_unknown()
    {
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var order = await Vendor().OrderAsync(Ordered, Ct);

        Assert.Equal(LeveeErrors.ProviderOutcomeUnknown, order.Error!.Code);
        Assert.Single(_transport.Sent);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    public async Task A_vendor_never_reached_is_unavailable_whatever_the_action(HttpRequestError error)
    {
        _transport.Throws(new HttpRequestException(error));

        var order = await Vendor().OrderAsync(Ordered, Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (order.Error!.Code, order.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_rate_limit_carries_its_wait_and_isnt_retried_even_when_safe()
    {
        _transport.Then(HttpStatusCode.TooManyRequests, with: r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(30)));

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(30)), (quote.Error!.Kind, quote.Error.Code, quote.Error.RetryAfter));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_refusal_for_now_is_transient_whatever_the_action_and_its_wait_is_kept_rather_than_waited()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable, with: r => r.Headers.RetryAfter = new(TimeSpan.FromMinutes(2)));

        var safe = await Vendor().LookupAsync("p", Ct);
        var unsafeOne = await Vendor().OrderAsync(Ordered, Ct);

        Assert.All([safe.Error!, unsafeOne.Error!], e => Assert.Equal((LeveeErrors.ProviderUnavailable, TimeSpan.FromMinutes(2)), (e.Code, e.RetryAfter)));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_attempt_that_doesnt_answer_in_time_is_retried_when_safe_and_unknown_when_not()
    {
        _transport.Hangs();

        var safe = await Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 2)).LookupAsync("p", Ct);
        var tried = _transport.Sent.Count;
        var unsafeOne = await Vendor(o => o.AttemptTimeout = TimeSpan.FromMilliseconds(50)).OrderAsync(Ordered, Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, 3), (safe.Error!.Code, tried));
        Assert.Equal((LeveeErrors.ProviderOutcomeUnknown, 4), (unsafeOne.Error!.Code, _transport.Sent.Count));
    }

    [Fact]
    public async Task A_call_is_held_to_its_total_timeout_across_its_retries()
    {
        _transport.Hangs();
        var watch = Stopwatch.StartNew();

        var quote = await Vendor(o => (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(150), 10))
            .LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(2, _transport.Sent.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_callers_cancellation_is_thrown_never_answered()
    {
        _transport.Hangs();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Vendor().LookupAsync("p", cancel.Token));
    }

    [Fact]
    public async Task The_authentication_handler_runs_for_every_attempt()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Vendor(client: c => c.AddHttpMessageHandler(() => new Auth())).LookupAsync("p", Ct);

        Assert.Equal(["Bearer token-1", "Bearer token-2"], _transport.Sent.Select(s => s.Auth));
    }

    [Fact]
    public async Task A_resilience_handler_of_the_apps_own_is_taken_out_so_an_unsafe_action_is_still_sent_once()
    {
        _transport.Then(HttpStatusCode.InternalServerError);

        var order = await Vendor(client: c => c.AddStandardResilienceHandler(), more: s => s.ConfigureHttpClientDefaults(d => d.AddStandardResilienceHandler()))
            .OrderAsync(Ordered, Ct);

        Assert.Equal(LeveeErrors.ProviderOutcomeUnknown, order.Error!.Code);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task Each_attempt_is_an_event_of_its_calls_span_linked_to_the_operation_its_made_in()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor();
        var context = new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.echo")!, new WorkScope(null, ReadOnly: true),
            DateTimeOffset.UnixEpoch);

        using (AmbientOperation.Enter(context))
        {
            await vendor.LookupAsync("p", Ct);
        }

        var call = Assert.Single(spans, s => s.DisplayName == "vendor lookup");
        Assert.Equal(new object?[] { "vendor", "lookup", "probe.echo", "ok", 2 },
            new[] { "levee.provider", "levee.provider.action", "levee.operation", "levee.outcome", "levee.provider.attempts" }.Select(call.GetTagItem));
        Assert.Equal([(1, 503), (2, 200)], call.Events.Select(e => ((int)e.Tags.Single(t => t.Key == "levee.provider.attempt").Value!,
            (int)e.Tags.Single(t => t.Key == "http.response.status_code").Value!)));
        var attempts = _logs.Entries.Where(e => e.Message.Contains("attempt", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, e => Assert.Contains($"call {call.GetTagItem("levee.provider.call")}, operation probe.echo", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Logs_hold_no_address_and_what_was_sent_and_read_is_redacted_by_its_marks()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":3}""");

        await Vendor().OrderAsync(Ordered, Ct);

        var logs = _logs.Entries.Select(e => e.Message).ToList();
        Assert.All(logs, m => Assert.DoesNotContain("vendor.test", m, StringComparison.Ordinal));
        Assert.All(logs, m => Assert.DoesNotContain("ada@example.com", m, StringComparison.Ordinal));
        Assert.All(logs, m => Assert.DoesNotContain("4242", m, StringComparison.Ordinal));
        var exchanged = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Debug);
        Assert.Contains("""{"part_number":"p-1","quantity":2,"email":"[personal]","card_number":"[secret]"}""", exchanged.Message, StringComparison.Ordinal);
        Assert.Contains("""{"id":"o-1","email":"[personal]","eta":3}""", exchanged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_is_logged_with_its_code_and_without_the_vendors_body()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com"}""");

        var order = await Vendor().OrderAsync(Ordered, Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, order.Error!.Code);
        var warning = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Contains(LeveeErrors.ProviderUnexpectedResponse, warning.Message, StringComparison.Ordinal);
        Assert.All(_logs.Entries, e => Assert.DoesNotContain("ada@example.com", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refusal_the_action_reads_is_the_vendor_answering_as_documented_not_failing()
    {
        _transport.Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""");

        await Vendor().FindAsync("p", Ct);

        var ended = Assert.Single(_logs.Entries, e => e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, ended.Level);
    }

    [Fact]
    public async Task What_an_actions_read_throws_is_its_own_bug_never_the_vendors_failure()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<IOException>(() => Vendor().FaultyAsync(Ct));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_send_in_a_local_function_is_the_action_its_written_in()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().LaterAsync(Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_send_from_a_method_that_isnt_an_action_is_a_bug()
    {
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().UndeclaredAsync(Ct));

        Assert.Contains("UndeclaredAsync", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData("https://evil.test/x")]
    [InlineData("//evil.test/x")]
    [InlineData("\\\\evil.test\\x")]
    public void A_path_that_isnt_under_the_base_address_is_refused(string path) =>
        Assert.Throws<ArgumentException>(() => ProviderRequest.Get(path));

    [Fact]
    public void A_typed_client_is_registered_once_naming_its_provider_and_each_action_once()
    {
        var unnamed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Unnamed>(_ => { }));
        var overloaded = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Overloaded>(_ => { }));
        var services = new ServiceCollection();
        services.AddLeveeProvider<Vendor>(_ => { });
        var twice = Assert.Throws<InvalidOperationException>(() => services.AddLeveeProvider<Vendor>(_ => { }));

        Assert.Contains("[Provider(", unnamed.Message, StringComparison.Ordinal);
        Assert.Contains("GoAsync", overloaded.Message, StringComparison.Ordinal);
        Assert.Contains("twice", twice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 10_000, 3)]
    [InlineData(30_000, 31_000, 3)]
    [InlineData(30_000, 10_000, -1)]
    public void Timeouts_and_retries_out_of_bounds_are_refused_as_its_registered(int total, int attempt, int retries) =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Vendor>(_ => { }, o =>
            (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(total), TimeSpan.FromMilliseconds(attempt), retries)));
}
