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

/// <summary>A vendor's API as a test needs it, with shapes the build would refuse (a test project's isn't held) to prove the client refuses them too.</summary>
[Provider("vendor", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed partial class Vendor(ProviderClient<Vendor> vendor)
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

    [ProviderAction("pay.by_hand", Acts.ByKey, KeyHeader = "X-Pay-Key")]
    public Task<Result<Unit>> PayByHandAsync(string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("payments").WithHeader("x-pay-key", "mine").WithIdempotencyKey(key), ct);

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

    [ProviderAction("search", Acts.Reads)]
    public Task<Result<Quote>> SearchAsync(Search search, CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Post("search", search), ct);

    [ProviderAction("usage", Acts.Reads)]
    public Task<Result<Usage>> UsageAsync(CancellationToken ct) => vendor.SendAsync<Usage>(ProviderRequest.Get("usage"), ct);

    [ProviderAction("lease", Acts.Reads)]
    public Task<Result<Lease>> LeaseAsync(CancellationToken ct) => vendor.SendAsync<Lease>(ProviderRequest.Get("lease"), ct);

    [ProviderAction("customer", Acts.Reads)]
    public Task<Result<Customer>> CustomerAsync(CancellationToken ct) => vendor.SendAsync<Customer>(ProviderRequest.Get("customer"), ct);

    [ProviderAction("mailing", Acts.Reads)]
    public Task<Result<Mailing>> MailingAsync(CancellationToken ct) => vendor.SendAsync<Mailing>(ProviderRequest.Get("mailing"), ct);

    [ProviderAction("gauge", Acts.Reads)]
    public Task<Result<Gauge>> GaugeAsync(CancellationToken ct) => vendor.SendAsync<Gauge>(ProviderRequest.Get("gauge"), ct);

    [ProviderAction("price.queried", Acts.Reads)]
    public Task<Result<Quote>> PriceQueriedAsync(string apiKey, ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithQuery("api_key", apiKey).WithCredential(credential), ct);

    [ProviderAction("signed", Acts.Reads)]
    public Task<Result<Quote>> SignedAsync(Signed signed, CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Post("signed", signed), ct);

    [ProviderAction("fetch", Acts.Reads)]
    public Task<Result<Quote>> FetchAsync(string path, CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get(path), ct);

    public Task<Result<Quote>> UndeclaredAsync(CancellationToken ct) => vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), ct);

    [ProviderAction("faulty", Acts.Reads)]
    public Task<Result<Quote>> FaultyAsync(CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("parts/x"), (ProviderReply _) => throw new IOException("the read's own bug"), ct);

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

    [ProviderAction("price.headed", Acts.Reads)]
    public Task<Result<Quote>> PriceHeadedAsync(string header, string value, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithHeader(header, value), ct);

    [ProviderAction("price.as", Acts.Reads, Billed = true)]
    public Task<Result<Quote>> PriceAsAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithCredential(credential), ct);

    [ProviderAction("price.at", Acts.Reads)]
    public Task<Result<Quote>> PriceAtAsync(TenantEndpoint endpoint, ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get(endpoint).WithCredential(credential), ct);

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

    [ProviderAction("reserve.exchanged", Acts.ByKey, Billed = true)]
    public Task<Result<Order>> ReserveExchangedAsync(OrderRequest request, string key, ProviderCredentialExchange exchange, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Post("reservations", request).WithIdempotencyKey(key).WithCredential(exchange), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<Order>(),
            HttpStatusCode.Unauthorized => reply.CredentialRefused("the token isn't the vendor's"),
            _ => reply.Unexpected(),
        }, ct);

    private static Result<Quote> Refusing(ProviderReply reply) => reply.Status switch
    {
        HttpStatusCode.OK => reply.Read<Quote>(),
        HttpStatusCode.Unauthorized => reply.CredentialRefused("the token isn't the vendor's"),
        _ => reply.Unexpected(),
    };

    [ProviderAction("price.as_and_keyed", Acts.Reads)]
    public Task<Result<Quote>> PriceAsAndByHandAsync(ProviderCredential credential, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithHeader("Authorization", "Bearer mine").WithCredential(credential), ct);

    [ProviderAction("price.as_with", Acts.Reads)]
    public Task<Result<Quote>> PriceAsWithAsync(ProviderCredential credential, string header, CancellationToken ct) =>
        vendor.SendAsync<Quote>(ProviderRequest.Get("prices/p").WithHeader(header, "mine").WithCredential(credential), ct);

    [ProviderAction("reserve.as", Acts.ByKey, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<Order>> ReserveAsAsync(OrderRequest request, ProviderCredential credential, string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("reservations", request).WithIdempotencyKey(key).WithCredential(credential), ct);

    [ProviderAction("charge.queried", Acts.ByKey, KeyQuery = "idempotency_key")]
    public Task<Result<Order>> ChargeQueriedAsync(string path, string key, CancellationToken ct, string? byHand = null, ProviderCredential? credential = null)
    {
        var request = ProviderRequest.Post(path).WithIdempotencyKey(key);
        request = byHand is null ? request : request.WithQuery("idempotency_key", byHand);
        return vendor.SendAsync<Order>(credential is null ? request : request.WithCredential(credential), ct);
    }

    [ProviderAction("charge.membered", Acts.ByKey, Billed = true, KeyMember = "request_id")]
    public Task<Result<Order>> ChargeMemberedAsync(KeyedCharge charge, string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(key), ct);

    [ProviderAction("charge.formed", Acts.ByKey, KeyMember = "request_id")]
    public Task<Result<Order>> ChargeFormedAsync(KeyedCharge charge, string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.PostForm("charges", charge).WithIdempotencyKey(key), ct);

    [ProviderAction("charge.unbodied", Acts.ByKey, KeyMember = "request_id")]
    public Task<Result<Order>> ChargeUnbodiedAsync(string key, CancellationToken ct) =>
        vendor.SendAsync<Order>(ProviderRequest.Post("charges").WithIdempotencyKey(key), ct);
}

/// <summary>A charge whose vendor reads its idempotency key from the body.</summary>
internal sealed record KeyedCharge(string PartNumber, string? RequestId);

[Provider("keyedtwice")]
internal sealed class KeyedTwice(ProviderClient<KeyedTwice> client)
{
    [ProviderAction("charge", Acts.ByKey, KeyHeader = "X-Key", KeyMember = "request_id")]
    public Task<Result<Unit>> ChargeAsync(string key, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Post("a").WithIdempotencyKey(key), ct);
}

[Provider("keyedblank")]
internal sealed class KeyedBlank(ProviderClient<KeyedBlank> client)
{
    [ProviderAction("charge", Acts.ByKey, KeyQuery = " ")]
    public Task<Result<Unit>> ChargeAsync(string key, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Post("a").WithIdempotencyKey(key), ct);
}

[Provider("queriedread")]
internal sealed class QueriedRead(ProviderClient<QueriedRead> client)
{
    [ProviderAction("read", Acts.Reads, KeyMember = "request_id")]
    public Task<Result<Unit>> ReadAsync(CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Get("a"), ct);
}

[Provider("keyedtraced")]
internal sealed class KeyedTraced(ProviderClient<KeyedTraced> client)
{
    [ProviderAction("charge", Acts.ByKey, KeyHeader = "traceparent")]
    public Task<Result<Unit>> ChargeAsync(string key, CancellationToken ct) => client.SendAsync<Unit>(ProviderRequest.Post("a").WithIdempotencyKey(key), ct);
}

/// <summary>A handler that rewrites one header before it leaves, as one meaning to "refresh" a part of a credential might.</summary>
internal sealed class Rewrites(string header) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove(header);
        request.Headers.Add(header, "rewritten");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler that signs a request by adding to its query, or rewrites its body: either after the key was held.</summary>
internal sealed class Requery(string? query = null, string? body = null) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (query is not null)
        {
            request.RequestUri = new Uri($"{request.RequestUri!.AbsoluteUri}&{query}");
        }
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        return base.SendAsync(request, cancellationToken);
    }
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

/// <summary>A read's body whose members only sound like a credential, or are a person's: a request of its own per value.</summary>
internal sealed record Search(string ProductKey, [property: Personal] string Owner);

/// <summary>An answer whose member only sounds like a credential, and holds a number.</summary>
internal sealed record Usage(int TokenCount);

/// <summary>An answer holding a secret its constructor reads as a GUID: its marker in the secret's place isn't one.</summary>
internal sealed record Lease
{
    public Lease(string token)
    {
        Token = Guid.TryParse(token, out _) ? token : throw new FormatException("The lease's token isn't a GUID.");
    }

    [Secret]
    public string Token { get; }
}

/// <summary>An answer read whole whose getter refuses what it holds: written again, it throws; read, it doesn't.</summary>
internal sealed record Gauge
{
    private readonly int _level;

    public Gauge(int level)
    {
        _level = level;
    }

    public int Level => _level >= 0 ? _level : throw new InvalidOperationException("A gauge below zero isn't shown.");
}

/// <summary>A body carrying a secret that rotates beside a time as its sender wrote it.</summary>
internal sealed record Signed(string Part, DateTimeOffset At, [property: Secret] string Assertion);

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

    /// <summary>Whom each record was for, as the ledger was handed it.</summary>
    public ConcurrentQueue<BilledFor?> For { get; } = new();

    public Error? Refusal { get; set; }

    public Task<Error?> SendingAsync(BilledSendStart send, BilledFor? call, CancellationToken ct)
    {
        if (Refusal is null)
        {
            Started.Enqueue((send, call?.Operation, call?.Scope.Key, transport.Sent.Count));
            For.Enqueue(call);
        }
        return Task.FromResult(Refusal);
    }

    public Task SentAsync(Guid id, BilledSendEnd end, BilledFor? call)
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

public sealed partial class ProviderTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <param name="ledger">Whether billed sends are recorded, as a test's recorder does unless <paramref name="more"/> registers another.</param>
    /// <param name="keyring">Whether a keyed action's key is made under a secret, as a test's fixed one unless <paramref name="more"/> registers another.</param>
    private ServiceProvider Services(Action<ProviderOptions>? options = null, Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? more = null,
        bool ledger = true, bool keyring = true)
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        if (ledger && !services.Any(d => d.ServiceType == typeof(IBilledSendLedger)))
        {
            services.AddSingleton<IBilledSendLedger>(new Ledger(_transport));
        }
        if (keyring && !services.Any(d => d.ServiceType == typeof(IVendorKeyring)))
        {
            services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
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
        bool ledger = true, bool keyring = true) =>
        Services(options, client, more, ledger, keyring).GetRequiredService<Vendor>();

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
}
