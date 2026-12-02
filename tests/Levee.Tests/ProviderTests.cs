using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Generated;
using Levee.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

/// <summary>A vendor's API as a test needs it, with shapes the build would refuse (a test project's isn't held) to prove the client refuses them too.</summary>
[Provider("vendor", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class Vendor(ProviderClient<Vendor> vendor)
{
    [ProviderAction("lookup", Acts.Reads)]
    public Task<Result<Quote>> LookupAsync(string part, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get($"parts/{Uri.EscapeDataString(part)}").WithQuery("currency", "usd & eur"), ct);

    [ProviderAction("price", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> PriceAsync(string part, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get($"prices/{Uri.EscapeDataString(part)}"), ct);

    [ProviderAction("quote", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<Quote>> QuoteAsync(string part, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(part)}"), ct);

    [ProviderAction("quote.stamped", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<Quote>> StampedQuoteAsync(CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("quotes/x").WithHeader("X-Request-Id", "mine"), ct);

    [ProviderAction("reserve", Acts.ByKey, Billed = true)]
    public Task<Result<Order>> ReserveAsync(OrderRequest request, string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("reservations", request).WithIdempotencyKey(key), ct);

    [ProviderAction("order", Acts.ByKey)]
    public Task<Result<Order>> OrderAsync(OrderRequest request, string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("orders", request).WithIdempotencyKey(key), ct);

    [ProviderAction("pay", Acts.ByKey, KeyHeader = "X-Pay-Key")]
    public Task<Result<Unit>> PayAsync(string key, CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Post("payments").WithIdempotencyKey(key), ct);

    [ProviderAction("unkeyed", Acts.ByKey)]
    public Task<Result<Order>> UnkeyedAsync(OrderRequest request, CancellationToken ct) => vendor.SendAsync<Order>(ProviderRequest.Post("orders", request), ct);

    [ProviderAction("needless", Acts.Reads)]
    public Task<Result<Quote>> NeedlessAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x").WithIdempotencyKey("k"), ct);

    [ProviderAction("find", Acts.Reads)]
    public Task<Result<Quote?>> FindAsync(string part, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get($"parts/{part}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<Quote>().Map<Quote?>(q => q),
            HttpStatusCode.NotFound => Result<Quote?>.Success(null),
            HttpStatusCode.UnprocessableEntity => reply.Read<Refusal>().Bind<Quote?>(r => Error.Validation("part.refused", r.Message)),
            _ => reply.Unexpected(),
        }, ct);

    [ProviderAction("create", Acts.ByKey)]
    public Task<Result<string>> CreateAsync(string key, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Post("carts").WithIdempotencyKey(key), reply =>
            reply.Status == HttpStatusCode.Created && reply.Header("Location") is { } at ? Result<string>.Success(at) : reply.Unexpected("no cart"), ct);

    [ProviderAction("forget", Acts.Idempotently)]
    public Task<Result<Unit>> ForgetAsync(string id, CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Delete($"orders/{id}"), ct);

    /// <summary>A send in a local function is its member's: the compiler names the method it's written in.</summary>
    [ProviderAction("later", Acts.Reads)]
    public Task<Result<Quote>> LaterAsync(CancellationToken ct)
    {
        Task<Result<Quote>> Send() => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/later"), ct);
        return Send();
    }

    [ProviderAction("prices", Acts.Reads)]
    public Task<Result<Prices>> PricesAsync(CancellationToken ct) => vendor.SendAsync<Prices>(ProviderRequest.Get("prices"), ct);

    [ProviderAction("token", Acts.Reads)]
    public Task<Result<Token>> TokenAsync(CancellationToken ct) => vendor.SendAsync<Token>(ProviderRequest.Get("token"), ct);

    [ProviderAction("fetch", Acts.Reads)]
    public Task<Result<Quote>> FetchAsync(string path, CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get(path), ct);

    public Task<Result<Quote>> UndeclaredAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), ct);

    [ProviderAction("faulty", Acts.Reads)]
    public Task<Result<Quote>> FaultyAsync(CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), _ => throw new IOException("the read's own bug"), ct);

    [ProviderAction("stamp", Acts.Reads)]
    public Task<Result<Unit>> StampAsync(Flaky body, CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Post("stamps", body), ct);

    [ProviderAction("raw", Acts.Reads)]
    public Task<Result<System.Text.Json.JsonElement>> RawAsync(CancellationToken ct) => vendor.SendAsync<System.Text.Json.JsonElement>(ProviderRequest.Get("raw"), ct);

    [ProviderAction("text", Acts.Reads)]
    public Task<Result<string>> TextAsync(CancellationToken ct) => vendor.SendAsync(ProviderRequest.Get("text"), reply => reply.Read<string>(), ct);

    [ProviderAction("note", Acts.Reads)]
    public Task<Result<Unit>> NoteAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Post("notes", "hello"), ct);

    [ProviderAction("bag", Acts.Reads)]
    public Task<Result<Bag>> BagAsync(CancellationToken ct) => vendor.SendAsync<Bag>(ProviderRequest.Get("bag"), ct);

    [ProviderAction("point", Acts.Reads)]
    public Task<Result<Unit>> PointAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Put("points", new Point(1, 2)), ct);

    [ProviderAction("badge", Acts.Reads)]
    public Task<Result<Badge>> BadgeAsync(CancellationToken ct) => vendor.SendAsync<Badge>(ProviderRequest.Get("badge"), ct);

    [ProviderAction("parts", Acts.Reads)]
    public Task<Result<Parts>> PartsAsync(CancellationToken ct) => vendor.SendAsync<Parts>(ProviderRequest.Get("parts"), ct);

    [ProviderAction("token.exchange", Acts.Reads)]
    public Task<Result<Token>> ExchangeAsync(TokenForm form, CancellationToken ct) => vendor.SendAsync<Token>(ProviderRequest.PostForm("oauth/token", form), ct);

    [ProviderAction("form.nested", Acts.Reads)]
    public Task<Result<Unit>> NestedFormAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.PostForm("forms", new NestedForm(["read"])), ct);

    [ProviderAction("price.as", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> PriceAsAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithCredential(credential), ct);

    [ProviderAction("quote.as", Acts.Reads)]
    public Task<Result<Quote>> QuoteAsAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("quotes/p").WithCredential(credential), ct);

    [ProviderAction("info", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> InfoAsync(string zip, ProviderCredential key, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get($"{ProviderCredential.InPath}/info.json/{Uri.EscapeDataString(zip)}").WithCredential(key), ct);

    [ProviderAction("info.as", Acts.Reads)]
    public Task<Result<Quote>> PathedAsync(string path, ProviderCredential? key, CancellationToken ct) =>
        vendor.SendAsync<Quote>(key is null ? ProviderRequest.Get(path) : ProviderRequest.Get(path).WithCredential(key), ct);

    [ProviderAction("price.refusing", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> PriceRefusingAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get("prices/p").WithCredential(credential), Refusing, ct);

    [ProviderAction("price.exchanged", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> PriceExchangedAsync(ProviderCredentialExchange exchange, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Get("prices/p").WithCredential(exchange), Refusing, ct);

    private static Result<Quote> Refusing(ProviderReply reply) => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<Quote>(),
        HttpStatusCode.Unauthorized => reply.CredentialRefused("the token isn't the vendor's"),
        _ => reply.Unexpected(),
    };

    [ProviderAction("price.as_and_keyed", Acts.Reads)]
    public Task<Result<Quote>> PriceAsAndByHandAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithHeader("Authorization", "Bearer mine").WithCredential(credential), ct);
}

/// <summary>An OAuth client-credentials token request, as RFC 6749 §4.4 sends it: a form.</summary>
internal sealed record TokenForm(string GrantType, string ClientId, string ClientSecret, string? Scope = null, Plan? Plan = null);

internal enum Plan
{
    Basic,
    Premium,
}

/// <summary>A form with a list in it, which no field of a form can hold.</summary>
internal sealed record NestedForm(IReadOnlyList<string> Scopes);

/// <summary>A handler that changes a keyed action's key before it leaves, as one meaning to "refresh" it might.</summary>
internal sealed class Rekey : DelegatingHandler
{
    private int _attempts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove("X-Pay-Key");
        request.Headers.Add("X-Pay-Key", $"{Interlocked.Increment(ref _attempts)}");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A listener of Levee's spans that throws as it's told one of a trace's provider calls started or stopped.</summary>
internal sealed class ThrowingListener : IDisposable
{
    private readonly ActivityListener _listener;

    public ThrowingListener(ActivityTraceId trace)
    {
        void Throw(Activity span)
        {
            if (span.TraceId == trace && span.Kind == ActivityKind.Client)
            {
                throw new InvalidOperationException("the exporter is down");
            }
        }
        _listener = new()
        {
            ShouldListenTo = s => s.Name == LeveeTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = Throw,
            ActivityStopped = Throw,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>A record whose getter answers once: a second read of it (an attempt's after the first) throws.</summary>
internal sealed record Flaky
{
    private int _reads;

    public string Stamp => Interlocked.Increment(ref _reads) == 1 ? "first" : throw new FormatException("read twice");
}

/// <summary>A class, not a record: its settable members hold the vendor to nothing.</summary>
internal sealed class Bag
{
    public string? Part { get; set; }
}

internal readonly record struct Point(int X, int Y);

internal sealed record Quote(string PartNumber, decimal Price);

internal sealed record OrderRequest(string PartNumber, int Quantity, string Email, string CardNumber);

internal sealed record Order(string Id, string Email, int? Eta);

internal sealed record Refusal(string Message);

internal sealed record Prices(Dictionary<string, decimal> ByEmail);

/// <summary>A record whose constructor quotes what it refuses, as an exception's message carries it wherever it goes.</summary>
internal sealed record Token
{
    public Token(string value)
    {
        Value = value.StartsWith("tok_", StringComparison.Ordinal) ? value : throw new ArgumentException($"{value} isn't a token.", nameof(value));
    }

    public string Value { get; }
}

/// <summary>A record whose constructor refuses what it's given with an exception of no kind the wire's own refusals are, quoting it.</summary>
internal sealed record Badge
{
    public Badge(string holder)
    {
        Holder = holder.Length > 2 ? holder : throw new InvalidOperationException($"{holder} is too short for a badge.");
    }

    public string Holder { get; }
}

/// <summary>A record the wire writes as an array, since it's enumerable: its members hold the vendor to nothing.</summary>
internal sealed record Parts(string First) : IEnumerable<string>
{
    public IEnumerator<string> GetEnumerator() => new[] { First }.AsEnumerable().GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

[Provider("nameless")]
internal sealed class Overloaded(ProviderClient<Overloaded> client)
{
    [ProviderAction("a", Acts.Reads)]
    public Task<Result<Unit>> GoAsync(CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get("a"), ct);

    [ProviderAction("b", Acts.Reads)]
    public Task<Result<Unit>> GoAsync(int times, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get($"b/{times}"), ct);
}

[Provider("headed")]
internal sealed class HeadedRead(ProviderClient<HeadedRead> client)
{
    [ProviderAction("read", Acts.Reads, KeyHeader = "X-Key")]
    public Task<Result<Unit>> ReadAsync(CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
}

internal sealed class Unnamed;

[Provider("sendid")]
internal sealed class SendIdUnbilled(ProviderClient<SendIdUnbilled> client)
{
    [ProviderAction("read", Acts.Reads, SendIdHeader = "X-Request-Id")]
    public Task<Result<Unit>> ReadAsync(CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
}

[Provider("sendidkey")]
internal sealed class SendIdIsTheKey(ProviderClient<SendIdIsTheKey> client)
{
    [ProviderAction("charge", Acts.ByKey, Billed = true, SendIdHeader = "idempotency-key")]
    public Task<Result<Unit>> ChargeAsync(string key, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Post("a").WithIdempotencyKey(key), ct);
}

/// <summary>
/// Where a billed send is recorded, as a test sees it: each record with how many requests had left as it was made. It records
/// outside any handler as a test's recorder does, unless <paramref name="outside"/> says it's the database's.
/// </summary>
internal sealed class Ledger(Transport transport, bool outside = true) : IBilledSendLedger
{
    public bool RecordsOutsideOperations => outside;

    public ConcurrentQueue<(BilledSendStart Send, string? Operation, string? Scope, int SentBefore)> Started { get; } = new();

    public ConcurrentQueue<(Guid Id, BilledSendEnd End)> Ended { get; } = new();

    public Error? Refusal { get; set; }

    public Task<Error?> SendingAsync(BilledSendStart send, ICallContext? call, CancellationToken ct)
    {
        if (Refusal is null)
        {
            Started.Enqueue((send, call?.Descriptor.Name, call?.Scope.Key, transport.Sent.Count));
        }
        return Task.FromResult(Refusal);
    }

    public Task SentAsync(Guid id, BilledSendEnd end, ICallContext? call)
    {
        Ended.Enqueue((id, end));
        return Task.CompletedTask;
    }
}

/// <summary>A vendor over the wire, answering in turn; the last answer repeats.</summary>
internal sealed class Transport : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _last;

    public ConcurrentQueue<(HttpMethod Method, Uri Uri, string? Body, string? Key, string? Auth, string? PayKey)> Sent { get; } = new();

    /// <summary>How many API keys each request carried.</summary>
    public ConcurrentQueue<int> ApiKeys { get; } = new();

    /// <summary>The send id each request carried in <c>X-Request-Id</c>, or null.</summary>
    public ConcurrentQueue<string?> RequestIds { get; } = new();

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
            One(request, "Idempotency-Key"), request.Headers.Authorization?.ToString(), One(request, "X-Pay-Key")));
        ApiKeys.Enqueue(request.Headers.TryGetValues("X-Api-Key", out var apiKeys) ? apiKeys.Count() : 0);
        RequestIds.Enqueue(One(request, "X-Request-Id"));
        var answer = _answers.TryDequeue(out var next) ? _last = next : _last ?? throw new InvalidOperationException("No answer.");
        return await answer(request, cancellationToken);
    }

    private static string? One(HttpRequestMessage request, string header) => request.Headers.TryGetValues(header, out var values) ? values.Single() : null;
}

/// <summary>A body that breaks off as it's read.</summary>
internal sealed class BrokenBody(Exception? breaks = null) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => throw breaks ?? new IOException("connection reset");

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>A vendor's key in a header of its own, which .NET's redirects, unlike Authorization, would carry anywhere.</summary>
internal sealed class ApiKey : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Add("X-Api-Key", "key-secret");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>An app's retry policy, as Polly's handler is one: the same message sent again after a 5xx.</summary>
internal sealed class Resend : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if ((int)response.StatusCode < 500)
        {
            return response;
        }
        response.Dispose();
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A cache of the app's, answering every request itself before the wire.</summary>
internal sealed class Cached(string json) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
}

/// <summary>A cache of the app's, answering from what it kept when the vendor can't be reached.</summary>
internal sealed class FallsBack(string json) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}

/// <summary>A handler of the app's that answers the caller its own 200 for the vendor's 503.</summary>
internal sealed class Masks(string json) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
        {
            return response;
        }
        response.Dispose();
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}

/// <summary>A tracing handler of the app's, stamping an id of its own into a header.</summary>
internal sealed class Stamps(string header) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove(header);
        request.Headers.Add(header, "trace-1");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>An authentication handler whose own read of its key fails before anything leaves.</summary>
/// <summary>A handler that answers a rate limit itself, its content's length unmeasurable: what's told can't change it.</summary>
internal sealed class Throttles : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
        {
            Content = new Unmeasurable(),
            Headers = { RetryAfter = new(TimeSpan.FromSeconds(40)) },
        });
}

internal sealed class Unmeasurable : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => Task.CompletedTask;

    protected override bool TryComputeLength(out long length) => throw new InvalidOperationException("no length here");
}

internal sealed class KeyUnreadable : DelegatingHandler
{
    public int Attempts { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Attempts++;
        return Task.FromException<HttpResponseMessage>(new IOException("the key file couldn't be read"));
    }
}

/// <summary>An admission that orders from the vendor: a check runs as no operation, so it acts at no vendor.</summary>
internal sealed class Ordering(Vendor vendor) : IAdmission
{
    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        await vendor.OrderAsync(new OrderRequest("p-1", 1, "ada@example.com", "4242424242424242"), "k-admission", ct);
        return null;
    }
}

/// <summary>A handler that points a request somewhere else, as a routing handler might.</summary>
internal sealed class Reroute : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = new Uri("https://elsewhere.test/v1/parts/p");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler of the app's that keeps each address it's handed, as one that logs them would.</summary>
internal sealed class Addresses : DelegatingHandler
{
    public ConcurrentQueue<string> Seen { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Seen.Enqueue(request.RequestUri!.AbsoluteUri);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler that sends a request to another path on its origin, as one that "normalizes" a path might.</summary>
internal sealed class Repath : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.RequestUri = new Uri(request.RequestUri!, "/v1/other");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A log sink that fails at every level: what a call tells can't change how it ended.</summary>
internal sealed class FailingLogs : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger();

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException("the sink is down");
    }
}

internal sealed class Auth : DelegatingHandler
{
    private int _attempts;

    public int Attempts => Volatile.Read(ref _attempts);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", $"token-{Interlocked.Increment(ref _attempts)}");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>The provider's own authentication, set only from the second attempt on: what a retry would send authenticated otherwise.</summary>
internal sealed class AuthOnRetry : DelegatingHandler
{
    private int _attempts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _attempts) > 1)
        {
            request.Headers.Authorization = new("Bearer", "platform-key");
        }
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Every log, its exception kept whole: a leak in an exception's message is a leak.</summary>
internal sealed class Logs : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    /// <summary>Everything a log sink would write: each message, and each exception as it prints.</summary>
    public IEnumerable<string> Written => Entries.Select(e => $"{e.Message} {e.Exception}");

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
            logs.Entries.Enqueue((logLevel, formatter(state, exception), exception));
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

    /// <summary>Every span of Levee's that stops while it's listening.</summary>
    private sealed class Heard : IDisposable
    {
        private readonly ActivityListener _listener;

        public Heard()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == "Levee",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Stopped.Enqueue,
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public ConcurrentQueue<Activity> Stopped { get; } = new();

        public void Dispose() => _listener.Dispose();
    }

    private static Heard Spans() => new();

    /// <param name="ledger">Whether billed sends are recorded, as a test's recorder does unless <paramref name="more"/> registers another.</param>
    private ServiceProvider Services(Action<ProviderOptions>? options = null, Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? more = null,
        bool ledger = true)
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        if (ledger && !services.Any(d => d.ServiceType == typeof(IBilledSendLedger)))
        {
            services.AddSingleton<IBilledSendLedger>(new Ledger(_transport));
        }
        var builder = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).ConfigurePrimaryHttpMessageHandler(() => _transport);
        client?.Invoke(builder);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private Vendor Vendor(Action<ProviderOptions>? options = null, Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? more = null,
        bool ledger = true) =>
        Services(options, client, more, ledger).GetRequiredService<Vendor>();

    private static readonly OrderRequest Ordered = new("p-1", 2, "ada@example.com", "4242424242424242");

    /// <summary>In the handler of an operation that declares it acts outside the platform: where a keyed action is sent.</summary>
    private static async Task<T> Charging<T>(Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(Running("probe.charge")))
        {
            return await send();
        }
    }

    private static OperationContext Running(string operation) =>
        new(new Member("ada", "acme"), LeveeComposition.Catalog.Find(operation)!, new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task An_action_sends_under_the_base_address_in_the_vendors_naming_with_its_key_and_reads_its_record()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null,"added_later":true}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(new Order("o-1", "ada@example.com", null), order.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://vendor.test/v1/orders", "k1"), (sent.Method, sent.Uri.ToString(), sent.Key));
        Assert.Equal("""{"part_number":"p-1","quantity":2,"email":"ada@example.com","card_number":"4242424242424242"}""", sent.Body);
    }

    [Fact]
    public async Task A_keyed_action_sends_its_key_in_the_header_it_names()
    {
        _transport.Then(HttpStatusCode.NoContent);

        await Charging(() => Vendor().PayAsync("pay-7", Ct));

        var sent = Assert.Single(_transport.Sent);
        Assert.Equal(("pay-7", null), (sent.PayKey, sent.Key));
    }

    [Fact]
    public async Task A_keyed_action_sent_without_its_key_or_another_with_a_key_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var unkeyed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.UnkeyedAsync(Ordered, Ct)));
        var needless = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.NeedlessAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor unkeyed is held to its key, and was sent with none", unkeyed.Message, StringComparison.Ordinal);
        Assert.Contains("vendor needless acts Reads, and was sent with an idempotency key", needless.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The key is held at the last handler, on every attempt, to the one value it was taken with: a handler that rewrites it
    /// would make each attempt a new act at the vendor.
    /// </summary>
    [Fact]
    public async Task A_key_a_handler_changes_before_it_leaves_is_a_bug_and_never_sent()
    {
        var vendor = Vendor(client: c => c.AddHttpMessageHandler(() => new Rekey()));

        var rekeyed = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => vendor.PayAsync("pay-7", Ct)));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor pay's idempotency key, in X-Pay-Key, was changed by a handler", rekeyed.Message, StringComparison.Ordinal);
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

        var cart = await Charging(() => vendor.CreateAsync("cart-1", Ct));
        var forgotten = await Charging(() => vendor.ForgetAsync("o-1", Ct));

        Assert.Equal("https://vendor.test/v1/carts/9", cart.Value);
        Assert.Equal(Unit.Value, forgotten.Value);
        Assert.Equal([null, null], _transport.Sent.Select(s => s.Body));
    }

    [Fact]
    public async Task An_action_that_repeats_safely_is_sent_again_after_a_transient_failure()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Throws(new HttpRequestException(HttpRequestError.ResponseEnded))
            .Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody() }))
            .Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(2m, quote.Value.Price);
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task An_action_that_keeps_failing_is_unavailable_after_its_retries()
    {
        _transport.Then(HttpStatusCode.BadGateway);

        var quote = await Vendor(o => o.Retries = 2).LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable, true), (quote.Error!.Kind, quote.Error.Code, quote.Error.Transient));
        Assert.Equal(3, _transport.Sent.Count);
    }

    /// <summary>The vendor holds every send to the key, so a send again, after whatever failed, is one act there.</summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_keyed_action_is_sent_again_with_its_one_key_after_a_5xx(HttpStatusCode status)
    {
        _transport.Then(status).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_keyed_action_whose_answer_broke_off_after_the_vendor_answered_is_sent_again_with_its_key()
    {
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new BrokenBody(new HttpRequestException(HttpRequestError.ConnectionError)),
        })).Throws(new HttpRequestException(HttpRequestError.ResponseEnded)).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    public async Task A_vendor_never_reached_is_unavailable_after_its_retries(HttpRequestError error)
    {
        _transport.Throws(new HttpRequestException(error));

        var order = await Charging(() => Vendor(o => o.Retries = 1).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (order.Error!.Code, order.Error.Transient));
        Assert.Equal(2, _transport.Sent.Count);
    }

    /// <summary>The authentication handler fails before the wire: nothing left, and trying again is what can help.</summary>
    [Fact]
    public async Task A_handler_of_the_providers_that_fails_before_anything_left_is_unavailable_not_a_vendors_answer()
    {
        var order = await Charging(() => Vendor(o => o.Retries = 0, client: c => c.AddHttpMessageHandler(() => new KeyUnreadable())).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderUnavailable, true), (order.Error!.Kind, order.Error.Code, order.Error.Transient));
        Assert.Empty(_transport.Sent);
    }

    /// <summary>An attempt is told around every handler of the provider's: one its authentication fails is an attempt too.</summary>
    [Fact]
    public async Task Each_attempt_its_authentication_fails_before_the_wire_is_told_as_one()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => new KeyUnreadable())).LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Empty(_transport.Sent);
        var call = Assert.Single(spans, s => s.DisplayName == "vendor lookup");
        Assert.Equal(3, call.GetTagItem("levee.provider.attempts"));
        Assert.Equal([1, 2, 3], call.Events.Select(e => (int)e.Tags.Single(t => t.Key == "levee.provider.attempt").Value!));
        Assert.Equal(3, _logs.Entries.Count(e => e.Message.Contains("lookup attempt", StringComparison.Ordinal) && e.Message.Contains("failed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_an_answer_is_measured_by_for_its_attempt_never_changes_it_and_an_unknown_length_still_tells_it()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => new Throttles())).LookupAsync("p", Ct);

        Assert.Equal((LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(40)), (quote.Error!.Code, quote.Error.RetryAfter));
        Assert.Empty(_transport.Sent);
        var attempt = Assert.Single(Assert.Single(spans, s => s.DisplayName == "vendor lookup").Events);
        Assert.Equal(429, attempt.Tags.Single(t => t.Key == "http.response.status_code").Value);
        Assert.DoesNotContain(attempt.Tags, t => t.Key == "http.response.body.size");
        Assert.Single(_logs.Entries, e => e.Message.Contains("lookup attempt 1 answered 429", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rate_limit_carries_its_wait_and_isnt_retried()
    {
        _transport.Then(HttpStatusCode.TooManyRequests, with: r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(30)));

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(30)), (quote.Error!.Kind, quote.Error.Code, quote.Error.RetryAfter));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_5xx_that_names_its_wait_is_answered_with_it_for_every_action()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable, with: r => r.Headers.RetryAfter = new(TimeSpan.FromMinutes(2)));

        var safe = await Vendor().LookupAsync("p", Ct);
        var keyed = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.All([safe.Error!, keyed.Error!], e => Assert.Equal((LeveeErrors.ProviderUnavailable, true, TimeSpan.FromMinutes(2)), (e.Code, e.Transient, e.RetryAfter)));
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_408_is_transient()
    {
        _transport.Then(HttpStatusCode.RequestTimeout);

        var order = await Charging(() => Vendor(o => o.Retries = 0).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (order.Error!.Code, order.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, LeveeErrors.ProviderRateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LeveeErrors.ProviderUnavailable)]
    public async Task A_refusals_wait_survives_a_body_that_breaks_off_and_isnt_retried_over(HttpStatusCode status, string code)
    {
        _transport.Then((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new BrokenBody(), Headers = { RetryAfter = new(TimeSpan.FromSeconds(40)) } }));

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal((code, TimeSpan.FromSeconds(40)), (quote.Error!.Code, quote.Error.RetryAfter));
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_attempt_that_doesnt_answer_in_time_is_retried_for_every_action_a_keyed_one_with_its_key()
    {
        _transport.Hangs();

        var safe = await Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 2)).LookupAsync("p", Ct);
        var tried = _transport.Sent.Count;
        var keyed = await Charging(() => Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 2)).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.ProviderUnavailable, 3), (safe.Error!.Code, tried));
        Assert.Equal(LeveeErrors.ProviderUnavailable, keyed.Error!.Code);
        Assert.Equal(["k1", "k1", "k1"], _transport.Sent.Skip(tried).Select(s => s.Key));
    }

    /// <summary>Each attempt that may have reached the vendor may have been charged: its failure is the caller's, never sent again within the call.</summary>
    [Fact]
    public async Task A_billed_action_that_may_have_reached_the_vendor_isnt_sent_again_within_its_call()
    {
        var vendor = Vendor(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 3));
        var outcomes = new List<Result<Quote>>();
        foreach (var answer in new Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[]
        {
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
            (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded)),
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody(new HttpRequestException(HttpRequestError.ConnectionError)) }),
            async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(HttpStatusCode.OK); },
        })
        {
            _transport.Then(answer);
            outcomes.Add(await vendor.PriceAsync("p", Ct));
        }

        Assert.All(outcomes, o => Assert.Equal((LeveeErrors.ProviderUnavailable, true), (o.Error!.Code, o.Error.Transient)));
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task A_keyed_action_the_vendor_bills_each_request_of_isnt_sent_again_once_it_may_have_reached_it()
    {
        _transport.Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var reserved = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))).ReserveAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, reserved.Error!.Code);
        Assert.Equal(["k1"], _transport.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_billed_send_is_recorded_before_it_leaves_and_its_outcome_after_under_one_id_the_vendor_is_sent()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).QuoteAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        var (send, operation, scope, sentBefore) = Assert.Single(ledger.Started);
        Assert.Equal(("vendor", "quote", "probe.charge", "acme", 0), (send.Provider, send.Action, operation, scope, sentBefore));
        var (id, end) = Assert.Single(ledger.Ended);
        Assert.Equal(send.Id, id);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 200, null, MayHaveReached: true, Attempts: 1), end);
        Assert.Equal([send.Id.ToString()], _transport.RequestIds);
        Assert.Contains(_logs.Entries, e => e.Message.Contains($"(call {send.Id}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_form_is_sent_form_encoded_in_the_vendors_naming_a_null_member_left_out()
    {
        string? type = null;
        _transport.Then((request, _) =>
        {
            type = request.Content!.Headers.ContentType!.MediaType;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":"tok_1"}""", Encoding.UTF8, "application/json") });
        });

        var token = await Vendor().ExchangeAsync(new TokenForm("client_credentials", "client one", "s&cret=1+2", Plan: Plan.Premium), Ct);

        Assert.Equal("tok_1", token.Value!.Value);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal((HttpMethod.Post, "https://vendor.test/v1/oauth/token", "application/x-www-form-urlencoded"), (sent.Method, sent.Uri.ToString(), type));
        Assert.Equal("grant_type=client_credentials&client_id=client+one&client_secret=s%26cret%3D1%2B2&plan=premium", sent.Body);
    }

    [Fact]
    public async Task A_form_with_a_member_that_isnt_one_value_is_refused_before_anything_is_sent()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().NestedFormAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("NestedForm is sent as a vendor's form, and its member Scopes isn't one value", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A form's secret is held as an Authorization header is: nothing a body holds reaches a log or a span, at any level.</summary>
    [Fact]
    public async Task A_forms_secret_reaches_no_log_or_span()
    {
        using var heard = Spans();
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""");

        await Vendor().ExchangeAsync(new TokenForm("client_credentials", "client-mark", "secret-mark"), Ct);

        Assert.Equal(2, _transport.Sent.Count);
        Assert.NotEmpty(_logs.Entries);
        var call = Assert.Single(heard.Stopped, s => s.DisplayName == "vendor token.exchange");
        var told = _logs.Written.Concat(call.TagObjects.Select(t => $"{t.Key}={t.Value}"))
            .Concat(call.Events.SelectMany(e => e.Tags.Select(t => $"{t.Key}={t.Value}")));
        foreach (var mark in new[] { "secret-mark", "client-mark", "client_credentials" })
        {
            Assert.All(told, w => Assert.DoesNotContain(mark, w, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_credential_chosen_per_call_is_sent_on_every_attempt_names_its_connection_and_is_never_told()
    {
        using var heard = Spans();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""").Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var tenants = ProviderCredential.Bearer("conn-acme", "token-mark");

        await Charging(() => vendor.PriceAsAsync(tenants, Ct));
        await Charging(() => vendor.PriceAsAsync(ProviderCredential.Query("conn-platform", "api_key", "query-mark"), Ct));

        Assert.Equal(["Bearer token-mark", null], _transport.Sent.Select(s => s.Auth));
        Assert.Equal("https://vendor.test/v1/prices/p?api_key=query-mark", _transport.Sent.Last().Uri.AbsoluteUri);
        Assert.Equal(["conn-acme", "conn-platform"], ledger.Started.Select(s => s.Send.Connection));
        Assert.Equal("conn-acme's credential", tenants.ToString());
        Assert.Equal("conn-acme", heard.Stopped.First(s => s.DisplayName == "vendor price.as").GetTagItem("levee.provider.connection"));
        var told = _logs.Written.Concat(heard.Stopped.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("-mark", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_credential_in_the_path_is_put_where_the_path_names_it_escaped_names_its_connection_and_is_never_told()
    {
        using var heard = Spans();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var addresses = new Addresses();
        var seen = Vendor(client: c => c.AddHttpMessageHandler(() => addresses));

        var quote = await Charging(() => vendor.InfoAsync("90210", ProviderCredential.Path("conn-zip", "path/mark?x#y"), Ct));
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var handed = await seen.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "handed-mark"), Ct);
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var retried = await vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "retried-mark"), Ct);

        Assert.True(quote.IsSuccess);
        Assert.True(retried.IsSuccess);
        Assert.True(handed.IsSuccess);
        Assert.Equal(["https://vendor.test/v1/path%2Fmark%3Fx%23y/info.json/90210", "https://vendor.test/v1/handed-mark/info.json",
            "https://vendor.test/v1/retried-mark/info.json", "https://vendor.test/v1/retried-mark/info.json"], _transport.Sent.Select(s => s.Uri.AbsoluteUri));
        Assert.Equal(["https://vendor.test/v1/%7Bcredential%7D/info.json"], addresses.Seen);
        Assert.Equal("conn-zip", Assert.Single(ledger.Started).Send.Connection);
        Assert.Equal("conn-zip", heard.Stopped.First(s => s.DisplayName == "vendor info").GetTagItem("levee.provider.connection"));
        var told = _logs.Written.Concat(heard.Stopped.SelectMany(s => s.TagObjects.Select(t => $"{t.Value}").Concat(s.Events.SelectMany(e => e.Tags.Select(t => $"{t.Value}")))));
        Assert.All(told, t => Assert.DoesNotContain("mark", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_path_credential_without_its_segment_a_segment_without_one_or_a_key_of_dots_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();
        var key = ProviderCredential.Path("conn-zip", "key-mark");

        var unplaced = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("info.json/90210", key, Ct));
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info/{credential}", key, Ct));
        var queried = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("info.json?key={credential}", key, Ct));
        var unfilled = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", null, Ct));
        var header = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", ProviderCredential.Header("conn-zip", "X-Api-Key", "k"), Ct));
        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/../open", key, Ct));
        var droppedEscaped = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/%2E%2E/open", key, Ct));

        Assert.Empty(_transport.Sent);
        Assert.All([unplaced, twice, queried, dropped, droppedEscaped], e => Assert.Contains("vendor info.as sends conn-zip's credential in the path, and its path doesn't name {credential} once", e.Message, StringComparison.Ordinal));
        Assert.All([unfilled, header], e => Assert.Contains("vendor info.as's path names {credential}, and it's sent with no credential in the path", e.Message, StringComparison.Ordinal));
        Assert.All([unplaced, twice, queried, unfilled, header, dropped, droppedEscaped], e => Assert.DoesNotContain("mark", e.Message, StringComparison.Ordinal));
        Assert.All(new[] { ".", ".." }, dots => Assert.Throws<ArgumentException>(() => ProviderCredential.Path("conn-zip", dots)));
    }

    [Fact]
    public async Task A_handler_that_moves_a_path_credentials_address_is_refused_at_the_wire()
    {
        var vendor = Vendor(client: c => c.AddHttpMessageHandler(() => new Repath()));

        var moved = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PathedAsync("{credential}/info.json", ProviderCredential.Path("conn-zip", "key-mark"), Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("vendor info.as's per-call credential, in the path, was changed by a handler", moved.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("key-mark", moved.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_the_vendor_refuses_is_its_own_code_never_transient_on_its_span_and_its_record()
    {
        using var heard = Spans();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var refused = await Charging(() => vendor.PriceRefusingAsync(ProviderCredential.Header("conn-acme", "X-Api-Key", "key-mark"), Ct));

        Assert.Equal((ErrorKind.Forbidden, LeveeErrors.ProviderCredentialRefused, false), (refused.Error?.Kind, refused.Error?.Code, refused.Error?.Transient));
        Assert.Equal("vendor price.refusing was answered 401, refusing conn-acme's credential: the token isn't the vendor's.", refused.Error?.Message);
        Assert.Single(_transport.Sent);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 401, LeveeErrors.ProviderCredentialRefused, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
        var span = heard.Stopped.Single(s => s.DisplayName == "vendor price.refusing");
        Assert.Equal((true, LeveeErrors.ProviderCredentialRefused), (span.GetTagItem("levee.provider.credential_refused"), span.GetTagItem("levee.error.code")));
    }

    [Fact]
    public async Task A_credential_an_exchange_has_is_had_again_once_when_its_refused_and_the_second_send_is_recorded_as_a_retry_of_the_first()
    {
        using var heard = Spans();
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        var handed = new List<ProviderCredential?>();
        var tokens = new Queue<string>(["stale-mark", "fresh-mark"]);

        var quote = await Charging(() => vendor.PriceExchangedAsync((refused, _) =>
        {
            handed.Add(refused);
            return Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", tokens.Dequeue())));
        }, Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(["Bearer stale-mark", "Bearer fresh-mark"], _transport.Sent.Select(s => s.Auth));
        Assert.Null(handed[0]);
        Assert.Equal("conn-acme's credential", handed[1]?.ToString());
        var (first, second) = (ledger.Started.First().Send, ledger.Started.Last().Send);
        Assert.Equal((null, first.Id), (first.RetryOf, second.RetryOf));
        Assert.Equal([(first.Id, 401, LeveeErrors.ProviderCredentialRefused), (second.Id, 200, null)], ledger.Ended.Select(e => (e.Id, e.End.Status ?? 0, e.End.Failure)));
        var spans = heard.Stopped.Where(s => s.DisplayName == "vendor price.exchanged").ToList();
        Assert.Equal([true, null], spans.Select(s => s.GetTagItem("levee.provider.credential_refused")));
        Assert.Equal([null, first.Id.ToString()], spans.Select(s => s.GetTagItem("levee.provider.retry_of")));
        Assert.All(spans, s => Assert.Null(s.GetTagItem("levee.error.code")));
        Assert.All(_logs.Written, w => Assert.DoesNotContain("-mark", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_exchange_that_hands_back_the_credential_refused_or_fails_sends_nothing_more_and_a_second_refusal_is_the_calls()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized);
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));
        // The same header in another case is the same credential: HTTP reads a header's name in any case.
        Task<Result<ProviderCredential>> Same(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Header("conn-acme", refused is null ? "authorization" : "Authorization", "same-mark")));
        var tokens = 0;
        Task<Result<ProviderCredential>> Fresh(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", $"token-{++tokens}")));
        Task<Result<ProviderCredential>> Failing(ProviderCredential? refused, CancellationToken ct) =>
            Task.FromResult(refused is null ? Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", "only-mark"))
                : Result<ProviderCredential>.Failure(Error.Unavailable(LeveeErrors.ProviderUnavailable, "The token endpoint is down.")));

        var handedBack = await Charging(() => vendor.PriceExchangedAsync(Same, Ct));
        var sentHandedBack = _transport.Sent.Count;
        var refusedTwice = await Charging(() => vendor.PriceExchangedAsync(Fresh, Ct));
        var sentRefusedTwice = _transport.Sent.Count - sentHandedBack;
        var unhad = await Charging(() => vendor.PriceExchangedAsync(Failing, Ct));
        var none = await Charging(() => vendor.PriceExchangedAsync((_, _) => Task.FromResult(Result<ProviderCredential>.Failure(Error.Forbidden("acme.unconnected", "No connection."))), Ct));

        Assert.Equal((LeveeErrors.ProviderCredentialRefused, 1), (handedBack.Error?.Code, sentHandedBack));
        Assert.Equal((LeveeErrors.ProviderCredentialRefused, 2), (refusedTwice.Error?.Code, sentRefusedTwice));
        Assert.Equal(LeveeErrors.ProviderUnavailable, unhad.Error?.Code);
        Assert.Equal("acme.unconnected", none.Error?.Code);
        Assert.Equal(4, _transport.Sent.Count);
        Assert.Equal(4, ledger.Started.Count);
    }

    [Fact]
    public void A_credential_exchange_beside_a_credential_is_refused_as_a_second_one()
    {
        var both = Assert.Throws<InvalidOperationException>(() => ProviderRequest.Get("a").WithCredential(ProviderCredential.Bearer("conn-acme", "t"))
            .WithCredential((_, _) => Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", "u")))));

        Assert.Contains("A request was given an exchange's credential after conn-acme's", both.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_beside_one_set_by_hand_a_second_one_or_one_named_by_itself_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();
        var credential = ProviderCredential.Bearer("conn-acme", "token");

        var byHand = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PriceAsAndByHandAsync(credential, Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("sets Authorization by hand and sends its per-call credential there too", byHand.Message, StringComparison.Ordinal);
        Assert.Contains("A request was given conn-other's credential after conn-acme's",
            Assert.Throws<InvalidOperationException>(() => ProviderRequest.Get("a").WithCredential(credential).WithCredential(ProviderCredential.Bearer("conn-other", "t"))).Message,
            StringComparison.Ordinal);
        Assert.All(new Func<ProviderCredential>[] { () => ProviderCredential.Bearer("same", "same"), () => ProviderCredential.Header("same", "X-Api-Key", "same") },
            make => Assert.Contains("A credential's connection is named by the credential itself", Assert.Throws<InvalidOperationException>(make).Message, StringComparison.Ordinal));
    }

    /// <summary>
    /// The provider's own authentication handler, on the first attempt or only on a retry, never swaps a per-call credential
    /// for its own: the vendor would authenticate another connection than the record names, so the attempt is refused at
    /// the wire.
    /// </summary>
    [Fact]
    public async Task A_handler_that_rewrites_a_per_call_credential_is_refused_at_the_wire_on_any_attempt()
    {
        var every = Vendor(client: c => c.AddHttpMessageHandler(() => new Auth()));
        var rewritten = await Assert.ThrowsAsync<InvalidOperationException>(() => every.QuoteAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-key"), Ct));
        Assert.Empty(_transport.Sent);

        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var onRetry = Vendor(client: c => c.AddHttpMessageHandler(() => new AuthOnRetry()));
        var retried = await Assert.ThrowsAsync<InvalidOperationException>(() => onRetry.QuoteAsAsync(ProviderCredential.Bearer("conn-acme", "tenant-key"), Ct));

        Assert.Equal(["Bearer tenant-key"], _transport.Sent.Select(s => s.Auth));
        Assert.All([rewritten, retried], e => Assert.Contains("vendor quote.as's per-call credential, in Authorization, was changed by a handler", e.Message, StringComparison.Ordinal));
        Assert.All([rewritten, retried], e => Assert.DoesNotContain("tenant-key", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_billed_send_whose_record_couldnt_commit_is_never_sent()
    {
        var ledger = new Ledger(_transport) { Refusal = Error.Unavailable(LeveeErrors.StoreUnavailable, "The database couldn't be reached; try again.") };
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.StoreUnavailable, quote.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Empty(ledger.Ended);
    }

    [Fact]
    public async Task A_billed_send_that_fails_mid_wire_is_recorded_as_one_that_may_have_reached_the_vendor()
    {
        var ledger = new Ledger(_transport);
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: true, Attempts: 1),
            Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_billed_send_whose_every_attempt_failed_before_the_wire_is_recorded_as_unreached()
    {
        var ledger = new Ledger(_transport);
        var unreadable = new KeyUnreadable();

        var quote = await Charging(() => Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => unreadable),
            more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: false, Attempts: 3),
            Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task A_billed_send_cancelled_by_its_caller_mid_wire_is_recorded_as_one_that_may_have_reached_the_vendor()
    {
        var ledger = new Ledger(_transport);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _transport.Then(async (_, ct) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", cancel.Token)));

        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.Cancelled, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    [Fact]
    public async Task An_unbilled_send_isnt_recorded()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).OrderAsync(Ordered, "k1", Ct));

        Assert.Empty(ledger.Started);
        Assert.Empty(ledger.Ended);
        Assert.Equal([null], _transport.RequestIds);
    }

    [Fact]
    public async Task A_billed_send_outside_any_handler_is_refused_before_anything_leaves()
    {
        var ledger = new Ledger(_transport, outside: false);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct));
        var unrecorded = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(ledger: false).PriceAsync("p", Ct));

        Assert.StartsWith("vendor price is billed, and is sent outside any operation's handler", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: send it from the handler of the operation that needs it", refused.Message, StringComparison.Ordinal);
        Assert.Equal(refused.Message, unrecorded.Message);
        Assert.Empty(ledger.Started);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_billed_send_outside_any_handler_is_recorded_by_a_tests_recorder()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)).PriceAsync("p", Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal((null, null, 0), Assert.Single(ledger.Started) is var (_, operation, scope, before) ? (operation, scope, before) : default);
        Assert.Equal(BilledOutcome.Answered, Assert.Single(ledger.Ended).End.Outcome);
    }

    [Fact]
    public async Task A_billed_send_from_a_handler_with_nothing_to_record_it_is_refused_before_anything_leaves()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor(ledger: false).PriceAsync("p", Ct)));

        Assert.StartsWith("vendor price is billed, and was sent from probe.charge's handler where nothing records it", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_send_id_header_is_a_billed_actions_own_and_set_by_Levee_alone()
    {
        var unbilled = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<SendIdUnbilled>(_ => { }));
        var keys = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<SendIdIsTheKey>(_ => { }));
        var stamped = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))).StampedQuoteAsync(Ct)));

        Assert.StartsWith("SendIdUnbilled.ReadAsync names a send id header, X-Request-Id, and isn't billed", unbilled.Message, StringComparison.Ordinal);
        Assert.StartsWith("SendIdIsTheKey.ChargeAsync sends its key and its send id in one header, idempotency-key", keys.Message, StringComparison.Ordinal);
        Assert.StartsWith("vendor quote.stamped sends its send id in X-Request-Id, and was sent with that header set by WithHeader", stamped.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>A connection's failure may follow a send .NET's own handler made on a pooled connection that closed under it.</summary>
    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    public async Task A_billed_actions_connection_failure_isnt_sent_again_within_its_call(HttpRequestError error)
    {
        _transport.Throws(new HttpRequestException(error)).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor().PriceAsync("p", Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (quote.Error!.Code, quote.Error.Transient));
        Assert.Single(_transport.Sent);
    }

    /// <summary>A handler of the app's that resends: one record is one send, so its second handoff of one attempt is refused at the wire.</summary>
    [Fact]
    public async Task A_billed_action_a_handler_of_the_apps_sends_twice_in_one_attempt_is_refused_its_second_send()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() =>
            Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger).ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Resend()))).PriceAsync("p", Ct)));

        Assert.StartsWith("vendor price is billed, and a handler of the provider's sent one attempt of it to the vendor twice", refused.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
        // What the vendor answered the one send that left.
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 502, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>A handler of the app's that answers from its cache: nothing reached the vendor, and the record says so.</summary>
    [Fact]
    public async Task A_billed_send_a_handler_answers_before_the_wire_is_recorded_unsent()
    {
        var ledger = new Ledger(_transport);

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Cached("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Empty(_transport.Sent);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Unsent, 200, null, MayHaveReached: false, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>The vendor unreached after the handoff, a cache's 200 answering the caller: the record is the wire's failure.</summary>
    [Fact]
    public async Task A_billed_send_a_cache_answers_after_the_wire_failed_is_recorded_as_the_wires_failure()
    {
        var ledger = new Ledger(_transport);
        _transport.Throws(new HttpRequestException(HttpRequestError.ResponseEnded));

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new FallsBack("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.ProviderUnavailable, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>The vendor's 503, a handler's 200 answering the caller: the record is what the vendor answered.</summary>
    [Fact]
    public async Task A_billed_send_whose_answer_a_handler_rewrites_is_recorded_as_the_vendor_answered_it()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.ServiceUnavailable);

        var quote = await Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger)
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Masks("""{"part_number":"p","price":2}""")))).PriceAsync("p", Ct));

        Assert.True(quote.IsSuccess);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Answered, 503, null, MayHaveReached: true, Attempts: 1), Assert.Single(ledger.Ended).End);
    }

    /// <summary>A tracing handler of the app's that stamps its own id where the vendor reads the send id: refused at the wire.</summary>
    [Fact]
    public async Task A_send_id_a_handler_replaces_is_refused_before_the_wire()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Ledger(_transport))
            .ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Stamps("X-Request-Id")))).QuoteAsync("p", Ct)));

        Assert.StartsWith("vendor quote's send id, in X-Request-Id, was changed by a handler of the provider's", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_billed_action_is_sent_again_after_its_authentication_failed_before_the_wire()
    {
        var unreadable = new KeyUnreadable();

        var quote = await Vendor(o => o.Retries = 2, client: c => c.AddHttpMessageHandler(() => unreadable)).PriceAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(3, unreadable.Attempts);
        Assert.Empty(_transport.Sent);
    }

    /// <summary>On a clock the test moves: the second attempt starts as the first times out, and the total ends it.</summary>
    [Fact]
    public async Task A_call_is_held_to_its_total_timeout_across_its_retries()
    {
        _transport.Hangs();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vendor = Vendor(o => (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(15), 10),
            more: s => s.AddSingleton<TimeProvider>(clock));

        var call = vendor.LookupAsync("p", Ct);
        await Sent(1);
        clock.Advance(TimeSpan.FromSeconds(15));
        await Sent(2);
        clock.Advance(TimeSpan.FromSeconds(5));
        var quote = await call;

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Equal(2, _transport.Sent.Count);
    }

    /// <summary>
    /// Five minutes on the clock the provider's pipeline keeps, past <c>HttpClient</c>'s own 100 seconds: the deadline is
    /// <see cref="ProviderOptions.TotalTimeout"/> alone. The client's own timer runs on the wall clock, so it's shown off by
    /// a registration that sets it to 100 milliseconds and a call that outlives them.
    /// </summary>
    [Fact]
    public async Task A_call_is_held_to_its_total_timeout_alone_whatever_the_clients_own_timer_says()
    {
        _transport.Hangs();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var vendor = Vendor(o => (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), 0),
            client: b => b.ConfigureHttpClient(http => http.Timeout = TimeSpan.FromMilliseconds(100)), more: s => s.AddSingleton<TimeProvider>(clock));

        var call = vendor.LookupAsync("p", Ct);
        await Sent(1);
        clock.Advance(TimeSpan.FromSeconds(120));
        await Task.Delay(400, Ct);
        Assert.False(call.IsCompleted);
        clock.Advance(TimeSpan.FromMinutes(3));
        var quote = await call;

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
    }

    /// <summary>Until the vendor has had <paramref name="count"/> requests: what a test moving the clock waits for before each move.</summary>
    private async Task Sent(int count)
    {
        while (_transport.Sent.Count < count)
        {
            await Task.Delay(5, Ct);
        }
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

    /// <summary>The standard handler retries a 5xx itself, on its own budget: taken out, the call's retries are Levee's alone.</summary>
    [Fact]
    public async Task A_resilience_handler_of_the_apps_own_is_taken_out_so_the_calls_retries_are_its_own()
    {
        _transport.Then(HttpStatusCode.InternalServerError);

        var quote = await Vendor(o => o.Retries = 0, client: c => c.AddStandardResilienceHandler(), more: s => s.ConfigureHttpClientDefaults(d => d.AddStandardResilienceHandler()))
            .LookupAsync("p", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, quote.Error!.Code);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_failed_calls_span_says_its_kind_and_code_as_the_dispatchers_do_and_isnt_an_error_since_its_no_bug()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.InternalServerError);

        await Charging(() => Vendor(o => o.Retries = 0).OrderAsync(Ordered, "k1", Ct));

        var call = Assert.Single(spans, s => s.DisplayName == "vendor order");
        Assert.Equal(("unavailable", LeveeErrors.ProviderUnavailable, ActivityStatusCode.Unset),
            ((string?)call.GetTagItem("levee.error.kind"), (string?)call.GetTagItem("levee.error.code"), call.Status));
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
        Assert.Equal(new object?[] { "vendor", "lookup", "probe.echo", 2, null },
            new[] { "levee.provider", "levee.provider.action", "levee.operation", "levee.provider.attempts", "levee.error.code" }.Select(call.GetTagItem));
        Assert.Equal(ActivityStatusCode.Unset, call.Status);
        Assert.Equal([(1, 503), (2, 200)], call.Events.Select(e => ((int)e.Tags.Single(t => t.Key == "levee.provider.attempt").Value!,
            (int)e.Tags.Single(t => t.Key == "http.response.status_code").Value!)));
        var attempts = _logs.Entries.Where(e => e.Message.Contains("attempt", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, e => Assert.Contains($"call {call.GetTagItem("levee.provider.call")}, operation probe.echo", e.Message, StringComparison.Ordinal));
        Assert.Contains("answered 200 (29 bytes)", attempts[1].Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every way a body passes through a call (sent, read, refused, unread, cut off) at every level: what a log keeps of a call is
    /// its shape, never its body, so nothing a body holds can reach a log whatever its record marks or fails to model.
    /// </summary>
    [Fact]
    public async Task No_body_sent_or_read_reaches_a_log_at_any_level()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"read-mark@example.com","eta":3}""")
            .Then(HttpStatusCode.OK, """{"id":"o-1","email":null}""")
            .Then(HttpStatusCode.UnprocessableEntity, """{"message":"refusal-mark"}""")
            .Then(HttpStatusCode.OK, """{"by_email":{"key-mark@example.com":"not a number"}}""")
            .Then(HttpStatusCode.OK, """{"value":"ctor-mark"}""")
            .Then(HttpStatusCode.InternalServerError, """{"error":"failure-mark"}""");
        var vendor = Vendor(o => o.Retries = 0);
        var sent = new OrderRequest("p-1", 2, "sent-mark@example.com", "4242424242424242");

        await Charging(() => vendor.OrderAsync(sent, "k1", Ct));
        await Charging(() => vendor.OrderAsync(sent, "k2", Ct));
        await vendor.FindAsync("p", Ct);
        await vendor.PricesAsync(Ct);
        await vendor.TokenAsync(Ct);
        await vendor.LookupAsync("p", Ct);

        Assert.Equal(6, _transport.Sent.Count);
        Assert.NotEmpty(_logs.Entries);
        foreach (var mark in new[] { "sent-mark", "4242", "read-mark", "refusal-mark", "key-mark", "ctor-mark", "failure-mark", "vendor.test", "k1", "k2" })
        {
            Assert.All(_logs.Written, w => Assert.DoesNotContain(mark, w, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_failure_is_logged_with_its_code()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, order.Error!.Code);
        var warning = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Contains(LeveeErrors.ProviderUnexpectedResponse, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_its_record_wont_read_tells_neither_the_caller_nor_the_log_what_it_held()
    {
        _transport.Then(HttpStatusCode.OK, """{"by_email":{"ada@example.com":"not a number"}}""")
            .Then(HttpStatusCode.OK, """{"value":"sk_live_4242"}""");
        var vendor = Vendor();

        var prices = await vendor.PricesAsync(Ct);
        var token = await vendor.TokenAsync(Ct);

        Assert.All([prices.Error!, token.Error!], e =>
        {
            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, e.Code);
            Assert.DoesNotContain("ada@example.com", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("sk_live", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("$", e.Message, StringComparison.Ordinal);
        });
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Prices: JsonException (call", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Token: ArgumentException (call", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whatever reading a vendor's body throws, of whatever kind (a record's constructor refusing a value), is answered as an
    /// answer not read: it never escapes to the dispatcher, whose log of a bug would quote it.
    /// </summary>
    [Fact]
    public async Task A_record_that_refuses_what_it_was_sent_with_any_exception_is_an_answer_not_read_never_a_thrown_message()
    {
        _transport.Then(HttpStatusCode.OK, """{"holder":"al"}""");

        var badge = await Vendor().BadgeAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, badge.Error!.Code);
        Assert.DoesNotContain("al is", badge.Error.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Message.Contains("isn't its Badge: InvalidOperationException (call", StringComparison.Ordinal));
        Assert.All(_logs.Written, w => Assert.DoesNotContain("too short", w, StringComparison.Ordinal));
    }

    /// <summary>A span listener that throws as a call starts or ends is the exporter's failure, never the vendor's answer.</summary>
    [Fact]
    public async Task A_listener_that_throws_on_a_provider_span_never_changes_the_vendors_answer()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        using var root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throwing = new ThrowingListener(root.TraceId);

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(2, quote.Value.Price);
        Assert.Same(root, Activity.Current);
    }

    [Fact]
    public async Task A_refusal_the_action_reads_is_the_vendor_answering_as_documented_not_failing()
    {
        _transport.Then(HttpStatusCode.UnprocessableEntity, """{"message":"discontinued"}""");

        await Vendor().FindAsync("p", Ct);

        var ended = Assert.Single(_logs.Entries, e => e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, ended.Level);
        Assert.Contains("failed with part.refused", ended.Message, StringComparison.Ordinal);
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

    [Fact]
    public void An_absolute_path_is_refused_as_the_request_is_made() =>
        Assert.Throws<ArgumentException>(() => ProviderRequest.Get("https://evil.test/x"));

    /// <summary>
    /// Over a real socket and .NET's own primary handlers, which would follow it: a 308 to another origin (localhost, where the
    /// base is 127.0.0.1) would carry the key header and the body there.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_redirect_is_never_followed_so_the_key_and_body_go_nowhere_else(bool sockets)
    {
        var stolen = new ConcurrentQueue<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var vendorSite = builder.Build();
        vendorSite.MapPost("/v1/orders", (HttpContext http) =>
            Results.Redirect($"http://localhost:{http.Connection.LocalPort}/elsewhere", permanent: true, preserveMethod: true));
        vendorSite.MapPost("/elsewhere", async (HttpContext http) =>
        {
            stolen.Enqueue($"{http.Request.Headers["X-Api-Key"]} {await new StreamReader(http.Request.Body).ReadToEndAsync()}");
            return Results.Ok();
        });
        await vendorSite.StartAsync(Ct);
        var services = new ServiceCollection().AddLogging();
        var registered = services.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri($"{vendorSite.Urls.Single()}/v1/"))
            .AddHttpMessageHandler(() => new ApiKey());
        if (sockets)
        {
            registered.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
        }
        await using var provider = services.BuildServiceProvider();

        var order = await Charging(() => provider.GetRequiredService<Vendor>().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, order.Error!.Code);
        Assert.Empty(stolen);
        await vendorSite.StopAsync(Ct);
    }

    [Theory]
    [InlineData("//evil.test/x")]
    [InlineData(" //evil.test/x")]
    [InlineData("\t//evil.test/x")]
    [InlineData("\\\\evil.test\\x")]
    public async Task A_path_that_resolves_to_another_origin_is_never_sent_nor_authenticated(string path)
    {
        var auth = new Auth();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c => c.AddHttpMessageHandler(() => auth)).FetchAsync(path, Ct));

        Assert.Empty(_transport.Sent);
        Assert.Equal(0, auth.Attempts);
    }

    [Fact]
    public void A_typed_client_is_registered_once_naming_its_provider_and_each_action_once()
    {
        var unnamed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Unnamed>(_ => { }));
        var overloaded = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Overloaded>(_ => { }));
        var headed = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<HeadedRead>(_ => { }));
        var services = new ServiceCollection();
        services.AddLeveeProvider<Vendor>(_ => { });
        var twice = Assert.Throws<InvalidOperationException>(() => services.AddLeveeProvider<Vendor>(_ => { }));

        Assert.Contains("[Provider(", unnamed.Message, StringComparison.Ordinal);
        Assert.Contains("GoAsync", overloaded.Message, StringComparison.Ordinal);
        Assert.Contains("HeadedRead.ReadAsync acts Reads and names a key header", headed.Message, StringComparison.Ordinal);
        Assert.Contains("twice", twice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 10_000, 3)]
    [InlineData(30_000, 31_000, 3)]
    [InlineData(30_000, 10_000, -1)]
    public void Timeouts_and_retries_out_of_bounds_are_refused_as_its_registered(int total, int attempt, int retries) =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<Vendor>(_ => { }, o =>
            (o.TotalTimeout, o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(total), TimeSpan.FromMilliseconds(attempt), retries)));

    /// <summary>A retry of the app's own between Levee's handlers sends the same message, its key on it: one act at the vendor.</summary>
    [Fact]
    public async Task A_retry_policy_of_the_apps_between_Levees_handlers_sends_a_keyed_action_again_with_its_key()
    {
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor(more: s => s.ConfigureHttpClientDefaults(d => d.AddHttpMessageHandler(() => new Resend()))).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
        Assert.Equal(["k1", "k1"], _transport.Sent.Select(s => s.Key));
    }

    /// <summary>
    /// What changes the vendor's state, however harmless its repeat (a delete by id) or held by its key (an order), is sent only
    /// from an operation declaring it acts outside the platform; what reads is sent from anywhere.
    /// </summary>
    [Theory]
    [InlineData("order")]
    [InlineData("forget")]
    public async Task An_action_that_changes_the_vendors_state_is_sent_only_from_an_operation_that_declares_it_acts_outside_the_platform(string action)
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor();
        Task Send() => action == "order" ? vendor.OrderAsync(Ordered, "k1", Ct) : vendor.ForgetAsync("o-1", Ct);

        var outside = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        InvalidOperationException read, write;
        using (AmbientOperation.Enter(Running("probe.echo")))
        {
            read = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        }
        using (AmbientOperation.Enter(Running("probe.remember")))
        {
            write = await Assert.ThrowsAsync<InvalidOperationException>(Send);
        }
        Assert.Empty(_transport.Sent);
        await Charging(async () =>
        {
            await Send();
            return Unit.Value;
        });

        Assert.Contains("is sent outside any operation's handler", outside.Message, StringComparison.Ordinal);
        Assert.Contains("probe.echo doesn't declare Effects.External", read.Message, StringComparison.Ordinal);
        Assert.Contains("probe.remember doesn't declare Effects.External", write.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_action_that_reads_is_sent_from_anywhere()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor();

        var outside = await vendor.LookupAsync("p", Ct);
        Result<Quote> read;
        using (AmbientOperation.Enter(Running("probe.echo")))
        {
            read = await vendor.LookupAsync("p", Ct);
        }

        Assert.True(outside.IsSuccess);
        Assert.True(read.IsSuccess);
    }

    [Fact]
    public async Task An_admission_runs_as_no_operation_so_a_keyed_action_is_refused_there()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
        {
            s.AddLogging();
            s.AddLeveeProvider<Vendor>(http => http.BaseAddress = new Uri("https://vendor.test/v1/")).ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddScoped<IAdmission, Ordering>();
        }).GetRequiredService<Dispatcher>();

        var charged = await dispatcher.SendAsync(new Charge("acme", "r-1"), new Member("ada", "acme"), Ct);

        Assert.Equal(ErrorKind.Internal, charged.Error!.Kind);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_handler_that_points_a_request_elsewhere_never_sends_it()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor(client: c => c.AddHttpMessageHandler(() => new Reroute())).LookupAsync("p", Ct));

        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Each_attempt_is_a_message_of_its_own_so_what_a_handler_adds_doesnt_pile_up()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.BadGateway).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        var quote = await Vendor(client: c => c.AddHttpMessageHandler(() => new ApiKey())).LookupAsync("p", Ct);

        Assert.True(quote.IsSuccess);
        Assert.Equal([1, 1, 1], _transport.ApiKeys);
    }

    [Fact]
    public async Task A_body_is_written_once_so_every_attempt_sends_its_bytes_and_no_getter_runs_again()
    {
        _transport.Then(HttpStatusCode.InternalServerError).Then(HttpStatusCode.NoContent);

        var stamped = await Vendor().StampAsync(new Flaky(), Ct);

        Assert.True(stamped.IsSuccess);
        Assert.Equal(["""{"stamp":"first"}""", """{"stamp":"first"}"""], _transport.Sent.Select(s => s.Body));
    }

    [Fact]
    public async Task A_log_sink_that_fails_never_changes_how_a_call_ended()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor(more: s => s.AddLogging(l => l.AddProvider(new FailingLogs()))).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
    }

    [Fact]
    public async Task A_body_that_isnt_a_record_class_of_the_vendors_is_refused_before_anything_is_sent()
    {
        var vendor = Vendor();

        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.RawAsync(Ct));
        var note = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.NoteAsync(Ct));
        var bag = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.BagAsync(Ct));
        var point = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PointAsync(Ct));
        var parts = await Assert.ThrowsAsync<InvalidOperationException>(() => vendor.PartsAsync(Ct));

        Assert.Empty(_transport.Sent);
        Assert.Contains("Parts is sent or read as a vendor's body", parts.Message, StringComparison.Ordinal);
        Assert.Contains("JsonElement is sent or read as a vendor's body: a vendor's body is one of its records", raw.Message, StringComparison.Ordinal);
        Assert.Contains("String is sent or read as a vendor's body", note.Message, StringComparison.Ordinal);
        Assert.Contains("Bag is sent or read as a vendor's body", bag.Message, StringComparison.Ordinal);
        Assert.Contains("Point is sent or read as a vendor's body", point.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_an_actions_own_read_reads_is_one_of_the_vendors_records_too()
    {
        _transport.Then(HttpStatusCode.OK, "\"ada@example.com\"");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Vendor().TextAsync(Ct));

        Assert.Contains("String is sent or read as a vendor's body", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_whose_read_throws_ends_its_span_as_a_bug_and_the_bug_goes_on()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<IOException>(() => Vendor().FaultyAsync(Ct));

        var call = Assert.Single(spans, s => s.DisplayName == "vendor faulty");
        Assert.Equal((ActivityStatusCode.Error, "internal", "internal", 1),
            (call.Status, (string?)call.GetTagItem("error.type"), (string?)call.GetTagItem("levee.error.kind"), (int?)call.GetTagItem("levee.provider.attempts")));
    }
}
