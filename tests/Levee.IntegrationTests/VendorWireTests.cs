using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using Levee.Http;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.IntegrationTests;

[Provider("parts", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class PartsApi(ProviderClient<PartsApi> parts)
{
    [ProviderAction("parts.find", Acts.Reads)]
    public Task<Result<PartRecord>> FindAsync(string number, CancellationToken ct, ProviderCredential? credential = null) =>
        parts.SendAsync<PartRecord>(credential is null
            ? ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}").WithQuery("currency", "usd & eur").WithHeader("X-Api-Version", "2")
            : ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}").WithQuery("currency", "usd & eur").WithHeader("X-Api-Version", "2").WithCredential(credential), ct);

    [ProviderAction("parts.reserve", Acts.ByKey)]
    public Task<Result<PartRecord>> ReserveAsync(PartReservation reservation, string key, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("reservations", reservation).WithIdempotencyKey(key), ct);

    [ProviderAction("parts.reserve_queried", Acts.ByKey, KeyQuery = "idempotency_key")]
    public Task<Result<PartRecord>> ReserveQueriedAsync(PartReservation reservation, string key, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("reservations", reservation).WithIdempotencyKey(key), ct);

    [ProviderAction("parts.reserve_membered", Acts.ByKey, KeyMember = "reservation_id")]
    public Task<Result<PartRecord>> ReserveMemberedAsync(KeyedReservation reservation, string key, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("reservations", reservation).WithIdempotencyKey(key), ct);

    [ProviderAction("parts.stock", Acts.Reads)]
    public Task<Result<PartRecord>> StockAsync(CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Get("parts/p-1/stock").WithQuery("currency", "usd").WithHeader("X-Api-Key", "{key}"), ct);

    [ProviderAction("parts.touch", Acts.Reads)]
    public Task<Result<string>> TouchAsync(CancellationToken ct) =>
        parts.SendAsync(ProviderRequest.Get("touch"), reply => Result<string>.Success(reply.Header("Content-Type") ?? "none"), ct);

    [ProviderAction("parts.priced", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<PartRecord>> PricedAsync(ProviderCredential credential, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Get("prices/p-1").WithCredential(credential), ct);

    [ProviderAction("parts.info", Acts.Reads)]
    public Task<Result<PartRecord>> InfoAsync(string number, ProviderCredential key, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Get($"{ProviderCredential.InPath}/info/{Uri.EscapeDataString(number)}").WithCredential(key), ct);

    [ProviderAction("parts.quote", Acts.Reads, Billed = true)]
    public Task<Result<PartRecord>> QuoteAsync(string number, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(number)}"), ct);

    [ProviderAction("parts.order", Acts.Once)]
    public Task<Result<PartRecord>> OrderAsync(PartReservation order, string sendId, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("orders", order).WithIdempotencyKey(sendId), c => OrderedAsync(sendId, c), ct);

    /// <summary>As <see cref="OrderAsync"/>, its read a bug that throws whatever it's answered.</summary>
    [ProviderAction("parts.order_misread", Acts.Once)]
    public Task<Result<PartRecord>> OrderMisreadAsync(PartReservation order, string sendId, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("orders", order).WithIdempotencyKey(sendId), _ => throw new InvalidOperationException("The read's bug."),
            c => OrderedAsync(sendId, c), ct);

    [ProviderAction("parts.drawing", Acts.Reads)]
    public Task<Result<byte[]>> DrawingAsync(CancellationToken ct) =>
        parts.SendAsync(ProviderRequest.Get("parts/p-1/drawing").WithHeader("Accept", "image/png"), reply => reply.Bytes("image/png"), ct);

    [ProviderAction("parts.drawing_filed", Acts.ByKey)]
    public Task<Result<PartRecord>> FileDrawingAsync(byte[] png, string key, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Post("parts/p-1/drawings",
            ProviderContent.Related(ProviderPart.Json(new PartReservation("p-1", 1)), ProviderPart.Bytes("image/png", png))).WithIdempotencyKey(key), ct);

    [ProviderAction("parts.feed", Acts.Reads)]
    public Task<Result<ProviderStream<PartRecord>>> FeedAsync(CancellationToken ct) => parts.StreamAsync<PartRecord>(ProviderRequest.Get("parts/feed"), ct);

    [ProviderAction("parts.ordered", Acts.Reads)]
    public Task<Result<Landing<PartRecord>>> OrderedAsync(string sendId, CancellationToken ct) =>
        parts.SendAsync<Landing<PartRecord>>(ProviderRequest.Get($"orders/{Uri.EscapeDataString(sendId)}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<PartRecord>().Map(p => Landing.Of(p)),
            HttpStatusCode.NotFound => Landing<PartRecord>.Absent,
            _ => Landing<PartRecord>.Unknown,
        }, ct);
}

internal sealed record PartRecord(string PartNumber, decimal UnitPrice);

internal sealed record PartReservation(string PartNumber, int Quantity);

internal sealed record KeyedReservation(string PartNumber, int Quantity, string ReservationId);

/// <summary>A handler of the app's that rewrites what a key is in after Levee took it: a query parameter added again, a body made afresh.</summary>
internal sealed class Rekeying(bool body) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (body)
        {
            request.Content = new StringContent("""{"part_number":"p-1","quantity":3,"reservation_id":"other"}""", System.Text.Encoding.UTF8, "application/json");
        }
        else
        {
            request.RequestUri = new Uri($"{request.RequestUri!.AbsoluteUri}&idempotency_key=other");
        }
        return base.SendAsync(request, cancellationToken);
    }
}

[Provider("rates")]
internal sealed class RatesApi(ProviderClient<RatesApi> rates)
{
    [ProviderAction("rate", Acts.Reads)]
    public Task<Result<RateRecord>> RateAsync(CancellationToken ct) => rates.SendAsync<RateRecord>(ProviderRequest.Get("rate"), ct);
}

internal sealed record RateRecord(decimal Rate);

/// <summary>A second typed client naming the parts provider: a fake of "parts" can't tell which of the two it's for.</summary>
[Provider("parts")]
internal sealed class PartsAgainApi(ProviderClient<PartsAgainApi> parts)
{
    [ProviderAction("again", Acts.Reads)]
    public Task<Result<RateRecord>> AgainAsync(CancellationToken ct) => parts.SendAsync<RateRecord>(ProviderRequest.Get("again"), ct);
}

internal sealed class PartsKey(string key) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", key);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A transport of the app's own: what a wire faked for one provider never displaces elsewhere, nor is displaced by.</summary>
internal sealed class RatesTransport : HttpMessageHandler
{
    public int Sent { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"rate":0.05}""") });
    }
}

/// <summary>
/// Levee.Testing's fake of a vendor's wire: beneath the provider's own pipeline (its retries, its timeouts, its handlers, its
/// billed record, its key), one provider's alone, answering each send as queued and keeping what it was sent, credentials
/// compared and never printed.
/// </summary>
public sealed class VendorWireTests
{
    private const string Secret = "sk_live_secret";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (ServiceProvider Services, VendorWire Wire) Compose(Action<ProviderOptions>? options = null, Action<IServiceCollection>? more = null,
        Action<IHttpClientBuilder>? client = null, Action<IHttpClientBuilder>? afterWire = null)
    {
        var services = new ServiceCollection().AddLogging();
        var parts = services.AddLeveeProvider<PartsApi>(http => http.BaseAddress = new Uri("https://parts.test/v2/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).AddHttpMessageHandler(() => new PartsKey(Secret));
        client?.Invoke(parts);
        more?.Invoke(services);
        var wire = services.AddLeveeVendorWire("parts");
        afterWire?.Invoke(parts);
        return (services.BuildServiceProvider(), wire);
    }

    /// <summary>What an authentication handler may do on the way to the wire: fill a key in, add to a header, move the path, sign the query.</summary>
    private sealed class Meddling : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove("X-Api-Key");
            request.Headers.Add("X-Api-Key", Secret);
            request.Headers.Accept.Add(new("text/plain"));
            request.RequestUri = new UriBuilder(request.RequestUri!) { Path = "/v2/items/p-1/stock", Query = $"sig={Secret}" }.Uri;
            return base.SendAsync(request, cancellationToken);
        }
    }

    private static async Task<List<string>> Read(ProviderStream<PartRecord> stream)
    {
        var seen = new List<string>();
        await foreach (var part in stream.WithCancellation(Ct))
        {
            seen.Add($"{part.PartNumber}:{part.UnitPrice}");
        }
        return seen;
    }

    /// <summary>The key the vendor is sent for <paramref name="sendId"/> in an adapter's test, in no one's scope, under the test's fixed secret.</summary>
    private static string Unscoped(string sendId) => VendorKey.Of(FixedVendorKeyring.Testing.Secret, new WorkScope(null, ReadOnly: false) { Unscoped = true }, sendId);

    [Fact]
    public async Task A_streamed_answer_is_its_events_as_the_providers_wire_writes_them_each_send_reading_them_afresh()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Streams(HttpStatusCode.OK, events => events.Event(new PartRecord("p-1", 2m)).EventData("{\"part_number\":\n\"p-2\",\"unit_price\":3}", "part")).EveryTime();
        var parts = services.GetRequiredService<PartsApi>();

        await using var first = (await parts.FeedAsync(Ct)).Value;
        await using var second = (await parts.FeedAsync(Ct)).Value;

        Assert.Equal(["p-1:2", "p-2:3"], await Read(first));
        Assert.Equal(["p-1:2", "p-2:3"], await Read(second));
        Assert.Equal("text/event-stream", wire.Sent[0].Header("Accept"));
    }

    [Fact]
    public async Task A_streamed_answer_that_breaks_off_or_goes_quiet_hands_over_its_whole_events_first()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-09T12:00:00Z", CultureInfo.InvariantCulture));
        var idle = TimeSpan.FromSeconds(30);
        var (services, wire) = Compose(o => o.StreamIdleTimeout = idle, more: s => s.AddSingleton<TimeProvider>(clock));
        await using var _ = services;
        wire.Streams(HttpStatusCode.OK, events => events.Event(new PartRecord("p-1", 2m)).BreaksOff())
            .Streams(HttpStatusCode.OK, events => events.Event(new PartRecord("p-1", 2m)).GoesIdle());
        var parts = services.GetRequiredService<PartsApi>();

        foreach (var quiet in new[] { false, true })
        {
            await using var stream = (await parts.FeedAsync(Ct)).Value;
            await using var events = stream.GetAsyncEnumerator(Ct);
            Assert.True(await events.MoveNextAsync());
            var seen = events.Current.PartNumber;
            var next = events.MoveNextAsync().AsTask();
            // The read already waiting is woken by the silence; one that broke off fails with the clock still.
            if (quiet)
            {
                clock.Advance(idle);
            }
            var failed = await Assert.ThrowsAsync<OperationFailedException>(() => next);

            Assert.Equal("p-1", seen);
            Assert.True(failed.Error.Code == LeveeErrors.ProviderUnavailable, quiet ? "goes quiet" : "breaks off");
        }
        Assert.Equal(2, wire.Sent.Count);
    }

    [Fact]
    public async Task A_header_a_handler_filled_in_or_added_to_is_compared_never_read()
    {
        var (services, wire) = Compose(client: b => b.AddHttpMessageHandler(() => new Meddling()));
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        await services.GetRequiredService<PartsApi>().StockAsync(Ct);

        var sent = Assert.Single(wire.Sent);
        Assert.True(sent.Carries("X-Api-Key", Secret));
        var filled = Assert.Throws<InvalidOperationException>(() => sent.Header("X-Api-Key"));
        var added = Assert.Throws<InvalidOperationException>(() => sent.Header("Accept"));
        Assert.DoesNotContain(Secret, filled.Message + added.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_path_and_query_are_what_arrived_and_a_handlers_signature_is_never_read()
    {
        var (services, wire) = Compose(client: b => b.AddHttpMessageHandler(() => new Meddling()));
        await using var _ = services;

        var unanswered = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<PartsApi>().StockAsync(Ct));

        var sent = Assert.Single(wire.Sent);
        Assert.Equal(("items/p-1/stock", null), (sent.Path, sent.Query("currency")));
        var signed = Assert.Throws<InvalidOperationException>(() => sent.Query("sig"));
        Assert.DoesNotContain(Secret, unanswered.Message + signed.Message + sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_send_takes_the_next_answer_and_is_kept_as_its_action_sent_it()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.BadGateway).Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        var found = await services.GetRequiredService<PartsApi>().FindAsync("p 1", Ct);

        Assert.Equal(new PartRecord("p-1", 4.5m), found.Value);
        Assert.Equal([1, 2], wire.Sent.Select(s => s.Attempt));
        var sent = wire.Sent[1];
        Assert.Equal(("parts.find", "(none)", HttpMethod.Get, "parts/p%201"), (sent.Action, sent.Operation, sent.Method, sent.Path));
        Assert.Equal(("usd & eur", "2", null, null), (sent.Query("currency"), sent.Header("X-Api-Version"), sent.Query("missing"), sent.Header("X-Missing")));
        Assert.Equal("application/json", sent.Header("Accept"));
        Assert.Equal("parts.find (GET parts/p%201, attempt 2)", sent.ToString());
    }

    [Fact]
    public async Task A_record_sent_is_read_back_as_the_vendor_names_it()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.AnswersJson(HttpStatusCode.OK, """{"part_number":"p-1","unit_price":4.5}""");

        using (AdapterOperation.Enter())
        {
            await services.GetRequiredService<PartsApi>().ReserveAsync(new PartReservation("p-1", 3), "order-7:p-1", Ct);
        }

        var sent = Assert.Single(wire.Sent);
        Assert.Equal("""{"part_number":"p-1","quantity":3}""", sent.Body);
        Assert.Equal(new PartReservation("p-1", 3), sent.Read<PartReservation>());
        Assert.Equal(("order-7:p-1", Unscoped("order-7:p-1"), Unscoped("order-7:p-1"), AdapterOperation.Name), (sent.SendId, sent.Key, sent.Header("Idempotency-Key"), sent.Operation));
    }

    [Fact]
    public async Task A_keyed_action_carries_its_one_key_on_every_attempt()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Unreachable().Answers(HttpStatusCode.ServiceUnavailable).Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        using (AdapterOperation.Enter())
        {
            var reserved = await services.GetRequiredService<PartsApi>().ReserveAsync(new PartReservation("p-1", 3), "order-7:p-1", Ct);

            Assert.True(reserved.IsSuccess, reserved.Error?.Message);
        }
        Assert.Equal([Unscoped("order-7:p-1"), Unscoped("order-7:p-1"), Unscoped("order-7:p-1")], wire.Sent.Select(s => s.Key));
    }

    [Fact]
    public async Task A_send_with_no_answer_left_is_thrown_naming_the_send_and_never_its_credential()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.InternalServerError);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct));

        Assert.Contains("parts's wire was sent parts.find (GET parts/p-1, attempt 2) with no answer left for it", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, thrown.Message, StringComparison.Ordinal);
        Assert.Equal(2, wire.Sent.Count);
    }

    [Fact]
    public async Task Authentication_is_compared_never_read()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));
        var tenants = ProviderCredential.Query("tenant-7", "api_key", Secret);

        await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct, tenants);

        var sent = Assert.Single(wire.Sent);
        Assert.True(sent.Carries("Authorization", $"Bearer {Secret}"));
        Assert.False(sent.Carries("Authorization", "Bearer another"));
        Assert.True(sent.Carries(tenants));
        Assert.False(sent.Carries(ProviderCredential.Query("tenant-7", "api_key", "another")));
        Assert.Equal("tenant-7", sent.Connection);
        var header = Assert.Throws<InvalidOperationException>(() => sent.Header("Authorization"));
        Assert.Contains("Fix: compare it, Assert.True(sent.Carries(\"Authorization\", expected))", header.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => sent.Query("api_key"));
        Assert.DoesNotContain(Secret, $"{sent} {string.Join(", ", wire.Sent)}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_in_the_path_is_shown_as_its_placeholder_and_compared_never_read()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));
        var tenants = ProviderCredential.Path("tenant-7", $"{Secret}/x");

        await services.GetRequiredService<PartsApi>().InfoAsync("p 1", tenants, Ct);

        var sent = Assert.Single(wire.Sent);
        Assert.Equal("{credential}/info/p%201", sent.Path);
        Assert.True(sent.Carries(tenants));
        Assert.False(sent.Carries(ProviderCredential.Path("tenant-7", "another")));
        Assert.False(sent.Carries(ProviderCredential.Query("tenant-7", "key", $"{Secret}/x")));
        Assert.Equal("tenant-7", sent.Connection);
        Assert.DoesNotContain(Secret, $"{sent} {sent.Path} {string.Join(", ", wire.Sent)}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_in_a_header_is_compared_never_read()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));
        var tenants = ProviderCredential.Header("tenant-7", "X-Tenant-Key", Secret);

        await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct, tenants);

        var sent = Assert.Single(wire.Sent);
        Assert.True(sent.Carries(tenants));
        Assert.Throws<InvalidOperationException>(() => sent.Header("X-Tenant-Key"));
    }

    [Fact]
    public async Task A_credential_in_several_headers_is_compared_whole_and_none_of_its_headers_read()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));
        var tenants = ProviderCredential.Headers("tenant-7", ("X-Tenant-Account", "acct-7"), ("X-Tenant-Key", Secret));

        await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct, tenants);

        var sent = Assert.Single(wire.Sent);
        Assert.True(sent.Carries(tenants));
        Assert.True(sent.Carries(ProviderCredential.Headers("tenant-7", ("x-tenant-key", Secret), ("X-TENANT-ACCOUNT", "acct-7"))));
        Assert.False(sent.Carries(ProviderCredential.Headers("tenant-7", ("X-Tenant-Account", "acct-7"), ("X-Tenant-Key", "another"))));
        Assert.Equal("tenant-7", sent.Connection);
        Assert.Throws<InvalidOperationException>(() => sent.Header("X-Tenant-Account"));
        var key = Assert.Throws<InvalidOperationException>(() => sent.Header("x-tenant-key"));
        Assert.Equal("2", sent.Header("X-Api-Version"));
        Assert.DoesNotContain(Secret, $"{sent} {key.Message} {string.Join(", ", wire.Sent)}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_in_the_query_or_the_body_is_carried_as_taken_on_every_attempt()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Unreachable().Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m)).Unreachable().Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        using (AdapterOperation.Enter())
        {
            var queried = await services.GetRequiredService<PartsApi>().ReserveQueriedAsync(new PartReservation("p-1", 3), "order-7:p-1", Ct);
            var membered = await services.GetRequiredService<PartsApi>().ReserveMemberedAsync(new KeyedReservation("p-1", 3, "order-8:p-1"), "order-8:p-1", Ct);

            Assert.True(queried.IsSuccess, queried.Error?.Message);
            Assert.True(membered.IsSuccess, membered.Error?.Message);
        }
        Assert.Equal([Unscoped("order-7:p-1"), Unscoped("order-7:p-1"), Unscoped("order-8:p-1"), Unscoped("order-8:p-1")], wire.Sent.Select(s => s.Key));
        Assert.Equal(["order-7:p-1", "order-7:p-1", "order-8:p-1", "order-8:p-1"], wire.Sent.Select(s => s.SendId));
        Assert.Equal([Unscoped("order-7:p-1"), Unscoped("order-7:p-1"), null, null], wire.Sent.Select(s => s.Query("idempotency_key")));
        Assert.Equal([Unscoped("order-8:p-1"), Unscoped("order-8:p-1")], wire.Sent.Skip(2).Select(s => s.Read<KeyedReservation>().ReservationId));
        Assert.All(wire.Sent, s => Assert.Null(s.Header("Idempotency-Key")));
    }

    [Theory]
    [InlineData(false, "parts parts.reserve_queried's idempotency key, in the query's idempotency_key, was changed by a handler")]
    [InlineData(true, "parts parts.reserve_membered's idempotency key, in the body's reservation_id, was changed by a handler")]
    public async Task A_handler_that_rewrites_what_a_key_is_in_never_reaches_the_wire(bool body, string refused)
    {
        var (services, wire) = Compose(client: b => b.AddHttpMessageHandler(() => new Rekeying(body)));
        await using var _ = services;
        var api = services.GetRequiredService<PartsApi>();

        using (AdapterOperation.Enter())
        {
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => body
                ? api.ReserveMemberedAsync(new KeyedReservation("p-1", 3, "order-8:p-1"), "order-8:p-1", Ct)
                : api.ReserveQueriedAsync(new PartReservation("p-1", 3), "order-7:p-1", Ct));

            Assert.Contains(refused, thrown.Message, StringComparison.Ordinal);
        }
        Assert.Empty(wire.Sent);
    }

    [Fact]
    public async Task A_document_is_answered_as_its_bytes_under_its_media_type_every_time_it_repeats()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF, 0xFE, 0x80];
        wire.AnswersBody(HttpStatusCode.OK, "image/png", png).EveryTime();
        var parts = services.GetRequiredService<PartsApi>();

        var first = await parts.DrawingAsync(Ct);
        var second = await parts.DrawingAsync(Ct);

        Assert.Equal(png, first.Value);
        Assert.Equal(png, second.Value);
        Assert.Equal("image/png", wire.Sent[0].Header("Accept"));
    }

    [Fact]
    public async Task A_documents_parts_are_asserted_as_they_arrived()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF];
        wire.AnswersJson(HttpStatusCode.OK, """{"part_number":"p-1","unit_price":1}""");

        using (AdapterOperation.Enter())
        {
            Assert.True((await services.GetRequiredService<PartsApi>().FileDrawingAsync(png, "drawing-1", Ct)).IsSuccess);
        }

        var parts = wire.Sent[0].Parts;
        Assert.Equal(["application/json; charset=UTF-8", "image/png"], parts.Select(p => p.ContentType));
        Assert.Equal(new PartReservation("p-1", 1), parts[0].Read<PartReservation>());
        Assert.Equal(png, parts[1].Bytes.ToArray());
        Assert.StartsWith("multipart/related; boundary=", wire.Sent[0].Header("Content-Type"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_document_queued_under_what_isnt_a_media_type_is_refused_as_its_queued_and_queues_nothing()
    {
        var (services, wire) = Compose();
        await using var _ = services;

        Assert.Throws<FormatException>(() => wire.AnswersBody(HttpStatusCode.OK, "pdf", [0xFF]));
        wire.AnswersBody(HttpStatusCode.OK, "image/png", [0x89]);

        Assert.Equal([0x89], (await services.GetRequiredService<PartsApi>().DrawingAsync(Ct)).Value);
    }

    [Fact]
    public async Task A_document_answered_under_another_media_type_is_unexpected()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.AnswersBody(HttpStatusCode.OK, "image/jpeg; quality=high", [0xFF, 0xD8, 0xFF]);

        var drawing = await services.GetRequiredService<PartsApi>().DrawingAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, drawing.Error!.Code);
        Assert.Contains("image/jpeg, not image/png", drawing.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rate_limit_is_answered_with_its_wait_and_never_waited_out()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(30));

        var limited = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Equal((LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(30)), (limited.Error!.Code, limited.Error.RetryAfter));
        Assert.Single(wire.Sent);
    }

    [Fact]
    public async Task Each_attempt_takes_the_next_answer_and_the_call_is_unavailable_after_the_last()
    {
        var (services, wire) = Compose(o => o.Retries = 2);
        await using var _ = services;
        wire.Answers(HttpStatusCode.ServiceUnavailable).Unreachable().Answers(HttpStatusCode.BadGateway);

        var failed = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (failed.Error!.Code, failed.Error.Transient));
        Assert.Equal(3, wire.Sent.Count);
    }

    [Fact]
    public async Task A_vendor_down_for_every_attempt_is_answered_so_without_the_test_counting_them()
    {
        var (services, wire) = Compose(o => o.Retries = 5);
        await using var _ = services;
        wire.Unreachable().Answers(HttpStatusCode.ServiceUnavailable).EveryTime();

        var failed = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, failed.Error!.Code);
        Assert.Equal([1, 2, 3, 4, 5, 6], wire.Sent.Select(s => s.Attempt));
    }

    [Fact]
    public void Every_time_is_said_of_an_answer_queued_and_nothing_is_queued_after_it()
    {
        var wire = new ServiceCollection().AddLeveeVendorWire("parts");

        var nothing = Assert.Throws<InvalidOperationException>(() => wire.EveryTime());
        var after = Assert.Throws<InvalidOperationException>(() => wire.Answers(HttpStatusCode.BadGateway).EveryTime().Unreachable());

        Assert.Contains("has none queued", nothing.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: queue every other answer first, and EveryTime() on the last.", after.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_that_times_out_is_ended_by_its_attempts_timeout()
    {
        var (services, wire) = Compose(o => (o.AttemptTimeout, o.Retries) = (TimeSpan.FromMilliseconds(50), 0));
        await using var _ = services;
        wire.TimesOut();

        var late = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, late.Error!.Code);
        Assert.Contains("didn't answer in time", late.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_billed_send_that_may_have_reached_the_vendor_is_recorded_and_never_sent_again()
    {
        BilledSendRecorder? billed = null;
        var (services, wire) = Compose(more: s => billed = s.AddLeveeBilledSendRecorder());
        await using var _ = services;
        wire.Unreachable();

        var failed = await services.GetRequiredService<PartsApi>().QuoteAsync("p-1", Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, failed.Error!.Code);
        Assert.Single(wire.Sent);
        var send = Assert.Single(billed!.Sends);
        Assert.Equal((BilledOutcome.Failed, true), (send.Outcome, send.MayHaveReached));
    }

    /// <summary>An adapter's test of an action done once: sent inside an operation as production sends it, its marker kept in memory.</summary>
    [Fact]
    public async Task An_action_done_once_is_marked_by_the_recorder_and_its_resend_answers_its_read()
    {
        OnceRecorder? once = null;
        var (services, wire) = Compose(more: s => once = s.AddLeveeOnceRecorder());
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4m)).Answers(HttpStatusCode.OK, new PartRecord("p-1", 4m));
        var parts = services.GetRequiredService<PartsApi>();

        Result<PartRecord> first, again;
        using (AdapterOperation.Enter())
        {
            first = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
            again = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
        }
        var outside = await Record.ExceptionAsync(() => parts.OrderAsync(new PartReservation("p-1", 1), "order-2", Ct));

        Assert.Equal((4m, 4m), (first.Value.UnitPrice, again.Value.UnitPrice));
        Assert.Equal([("POST", "orders"), ("GET", "orders/order-1")], wire.Sent.Select(s => (s.Method.Method, s.Path)));
        Assert.Null(wire.Sent[0].Key);
        Assert.Equal(("parts parts.order", "order-1", "landed"), (once!.Marks.Single().Effect, once.Marks.Single().Key, once.Marks.Single().State));
        Assert.IsType<InvalidOperationException>(outside);
    }

    /// <summary>
    /// An attempt timed out inside its call's whole time ends the call, its marker pending: the read saying absent sends
    /// nothing again until the whole time has passed since the hand-off, then does.
    /// </summary>
    [Fact]
    public async Task The_recorder_sends_an_absent_action_again_only_once_its_hand_offs_whole_timeout_has_passed()
    {
        OnceRecorder? once = null;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-09T12:00:00Z", CultureInfo.InvariantCulture));
        var (attempt, total) = (TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
        var (services, wire) = Compose(o => (o.AttemptTimeout, o.TotalTimeout) = (attempt, total),
            more: s => once = s.AddSingleton<TimeProvider>(clock).AddLeveeOnceRecorder(),
            client: c => c.AddHttpMessageHandler(() => new HeldPast(clock, attempt)));
        await using var _ = services;
        wire.TimesOut().Answers(HttpStatusCode.NotFound).Answers(HttpStatusCode.NotFound).Answers(HttpStatusCode.NotFound)
            .Answers(HttpStatusCode.OK, new PartRecord("p-1", 4m));
        var parts = services.GetRequiredService<PartsApi>();
        var handedOff = clock.GetUtcNow();

        Result<PartRecord> lost, early, late, again;
        using (AdapterOperation.Enter())
        {
            lost = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
            early = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
            clock.Advance(handedOff + total - TimeSpan.FromTicks(1) - clock.GetUtcNow());
            late = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
            clock.Advance(TimeSpan.FromTicks(1));
            again = await parts.OrderAsync(new PartReservation("p-1", 1), "order-1", Ct);
        }

        Assert.Equal((LeveeErrors.ProviderUnavailable, LeveeErrors.EffectInFlight, LeveeErrors.EffectInFlight), (lost.Error?.Code, early.Error?.Code, late.Error?.Code));
        Assert.Equal(4m, again.Value.UnitPrice);
        Assert.Equal(["POST", "GET", "GET", "GET", "POST"], wire.Sent.Select(s => s.Method.Method));
        Assert.Equal("landed", once!.Marks.Single().State);
    }

    public enum Thrown
    {
        ByAHandler,
        ByTheRead,
        ByTheCallersCancellation,
    }

    /// <summary>
    /// What's thrown after the wire answered leaves the wire's evidence standing: its 2xx landed, never sent again, and its
    /// 401 unsent, the vendor having done nothing with it.
    /// </summary>
    [Theory]
    [InlineData(Thrown.ByAHandler, HttpStatusCode.OK, "landed")]
    [InlineData(Thrown.ByTheRead, HttpStatusCode.OK, "landed")]
    [InlineData(Thrown.ByTheCallersCancellation, HttpStatusCode.OK, "landed")]
    [InlineData(Thrown.ByAHandler, HttpStatusCode.Unauthorized, "unsent")]
    [InlineData(Thrown.ByTheRead, HttpStatusCode.Unauthorized, "unsent")]
    [InlineData(Thrown.ByTheCallersCancellation, HttpStatusCode.Unauthorized, "unsent")]
    public async Task An_action_done_once_that_throws_after_the_wire_answered_ends_as_the_wire_said(Thrown thrown, HttpStatusCode wireStatus, string state)
    {
        OnceRecorder? once = null;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var (services, wire) = Compose(more: s => once = s.AddLeveeOnceRecorder(), client: c => c.AddHttpMessageHandler(() => new AfterTheWire(thrown switch
        {
            Thrown.ByAHandler => _ => throw new InvalidOperationException("A handler's bug."),
            Thrown.ByTheCallersCancellation => answered =>
            {
                caller.Cancel();
                answered.Content = new Stalling();
                return answered;
            },
            _ => answered => answered,
        })));
        await using var _ = services;
        wire.Answers(wireStatus, new PartRecord("p-1", 4m));
        var parts = services.GetRequiredService<PartsApi>();

        Exception? failure;
        using (AdapterOperation.Enter())
        {
            failure = await Record.ExceptionAsync(() => thrown == Thrown.ByTheRead
                ? parts.OrderMisreadAsync(new PartReservation("p-1", 1), "order-1", caller.Token)
                : parts.OrderAsync(new PartReservation("p-1", 1), "order-1", caller.Token));
        }

        Assert.IsType(thrown == Thrown.ByTheCallersCancellation ? typeof(OperationCanceledException) : typeof(InvalidOperationException), failure, exactMatch: false);
        Assert.Single(wire.Sent);
        Assert.Equal(state, once!.Marks.Single().State);
    }

    /// <summary>The first POST, which the wire holds: the clock moved past its attempt's timeout as it waits, which fires the timeout.</summary>
    private sealed class HeldPast(FakeTimeProvider clock, TimeSpan attempt) : DelegatingHandler
    {
        private int _held;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Post && Interlocked.Exchange(ref _held, 1) == 0)
            {
                clock.Advance(attempt);
            }
            return sent;
        }
    }

    /// <summary>A handler of the app's, after the wire answered a POST: what it makes of the answer.</summary>
    private sealed class AfterTheWire(Func<HttpResponseMessage, HttpResponseMessage> then) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            return request.Method == HttpMethod.Post ? then(response) : response;
        }
    }

    /// <summary>A body that's never written: read until its reader gives up.</summary>
    private sealed class Stalling : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Only_its_providers_client_is_faked()
    {
        var rates = new RatesTransport();
        var plain = new RatesTransport();
        var (services, wire) = Compose(more: s =>
        {
            s.AddLeveeProvider<RatesApi>(http => http.BaseAddress = new Uri("https://rates.test/")).ConfigurePrimaryHttpMessageHandler(() => rates);
            s.AddHttpClient("plain").ConfigurePrimaryHttpMessageHandler(() => plain);
        });
        await using var _ = services;

        var rate = await services.GetRequiredService<RatesApi>().RateAsync(Ct);
        using var answered = await services.GetRequiredService<IHttpClientFactory>().CreateClient("plain").GetAsync(new Uri("https://plain.test/"), Ct);

        Assert.Equal(0.05m, rate.Value.Rate);
        Assert.Equal((1, 1), (rates.Sent, plain.Sent));
        Assert.Empty(wire.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_primary_handler_the_app_configures_before_or_after_never_displaces_the_wire(bool after)
    {
        var transport = new RatesTransport();
        Action<IHttpClientBuilder> configured = b => b.ConfigurePrimaryHttpMessageHandler(() => transport);
        var (services, wire) = after ? Compose(afterWire: configured) : Compose(client: configured);
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        var found = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.True(found.IsSuccess, found.Error?.Message);
        Assert.Single(wire.Sent);
        Assert.Equal(0, transport.Sent);
    }

    /// <summary>A provider's name is one registration's, so the wire a test fakes by name is never two clients'.</summary>
    [Fact]
    public void Two_typed_clients_of_one_provider_name_are_refused_as_the_second_registers()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            Compose(more: s => s.AddLeveeProvider<PartsAgainApi>(http => http.BaseAddress = new Uri("https://parts.test/v2/"))));

        Assert.StartsWith("PartsAgainApi is registered as provider parts, and PartsApi is provider parts already", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_time_never_revives_an_answer_already_given()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));
        await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Throws<InvalidOperationException>(() => wire.EveryTime());
    }

    /// <summary>What an earlier test of a shared Host left queued (it failed before its send) answers none of the next test's sends.</summary>
    [Fact]
    public async Task A_reset_drops_every_answer_left_queued_its_every_time_and_what_was_sent()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        var parts = services.GetRequiredService<PartsApi>();
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m)).Answers(HttpStatusCode.InternalServerError).EveryTime();
        await parts.FindAsync("p-1", Ct);

        wire.Reset();

        Assert.Empty(wire.Sent);
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-2", 1m));
        Assert.Equal(new PartRecord("p-2", 1m), (await parts.FindAsync("p-2", Ct)).Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => parts.FindAsync("p-3", Ct));
    }

    [Fact]
    public async Task An_answer_without_a_body_carries_no_content_type()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK).AnswersJson(HttpStatusCode.OK, "{}");
        var parts = services.GetRequiredService<PartsApi>();

        Assert.Equal("none", (await parts.TouchAsync(Ct)).Value);
        Assert.Equal("application/json; charset=utf-8", (await parts.TouchAsync(Ct)).Value);
    }

    [Fact]
    public async Task A_failure_that_names_its_wait_is_answered_with_it_and_not_sent_again()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.Answers(HttpStatusCode.ServiceUnavailable, retryAfter: TimeSpan.FromSeconds(10));

        var failed = await services.GetRequiredService<PartsApi>().FindAsync("p-1", Ct);

        Assert.Equal((LeveeErrors.ProviderUnavailable, TimeSpan.FromSeconds(10)), (failed.Error!.Code, failed.Error.RetryAfter));
        Assert.Single(wire.Sent);
    }

    [Fact]
    public async Task The_callers_cancellation_ends_a_send_that_times_out_and_is_thrown()
    {
        var (services, wire) = Compose();
        await using var _ = services;
        wire.TimesOut();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        caller.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => services.GetRequiredService<PartsApi>().FindAsync("p-1", caller.Token));

        Assert.Single(wire.Sent);
    }

    [Fact]
    public async Task A_billed_send_with_a_credential_chosen_per_call_is_recorded_under_its_connection_and_the_id_the_wire_saw()
    {
        BilledSendRecorder? billed = null;
        var (services, wire) = Compose(more: s => billed = s.AddLeveeBilledSendRecorder());
        await using var _ = services;
        wire.Answers(HttpStatusCode.OK, new PartRecord("p-1", 4.5m));

        await services.GetRequiredService<PartsApi>().PricedAsync(ProviderCredential.Bearer("tenant-7", Secret), Ct);

        var (send, sent) = (Assert.Single(billed!.Sends), Assert.Single(wire.Sent));
        Assert.Equal(("tenant-7", "tenant-7", send.Id.ToString()), (send.Connection, sent.Connection, sent.Header("X-Request-Id")));
        Assert.True(sent.Carries(ProviderCredential.Bearer("tenant-7", Secret)));
    }

    [Fact]
    public async Task A_provider_no_client_names_is_refused_before_anything_is_sent()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<PartsApi>(http => http.BaseAddress = new Uri("https://parts.test/v2/"));
        services.AddLeveeVendorWire("part");
        await using var provider = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<PartsApi>().FindAsync("p-1", Ct));

        Assert.Contains("No typed provider client names 'part', whose wire is faked; those registered are 'parts'.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wire_faked_twice_is_refused()
    {
        var services = new ServiceCollection();
        services.AddLeveeVendorWire("parts");

        var twice = Assert.Throws<InvalidOperationException>(() => services.AddLeveeVendorWire("parts"));

        Assert.Contains("parts's wire is faked twice", twice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_that_isnt_a_vendors_record_JSON_text_included_is_refused_as_its_queued()
    {
        var wire = new ServiceCollection().AddLeveeVendorWire("parts");

        Assert.Throws<InvalidOperationException>(() => wire.Answers(HttpStatusCode.OK, new List<PartRecord>()));
        Assert.Throws<InvalidOperationException>(() => wire.Answers(HttpStatusCode.OK, """{"part_number":"p-1"}"""));
        Assert.Throws<ArgumentOutOfRangeException>(() => wire.Answers(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromMilliseconds(1500)));
        Assert.Empty(wire.Sent);
    }
}
