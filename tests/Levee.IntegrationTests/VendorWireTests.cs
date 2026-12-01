using System.Net;
using System.Text.Json.Serialization;
using Levee.Http;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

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

    [ProviderAction("parts.quote", Acts.Reads, Billed = true)]
    public Task<Result<PartRecord>> QuoteAsync(string number, CancellationToken ct) =>
        parts.SendAsync<PartRecord>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(number)}"), ct);
}

internal sealed record PartRecord(string PartNumber, decimal UnitPrice);

internal sealed record PartReservation(string PartNumber, int Quantity);

[Provider("rates")]
internal sealed class RatesApi(ProviderClient<RatesApi> rates)
{
    [ProviderAction("rate", Acts.Reads)]
    public Task<Result<RateRecord>> RateAsync(CancellationToken ct) => rates.SendAsync<RateRecord>(ProviderRequest.Get("rate"), ct);
}

internal sealed record RateRecord(decimal Rate);

internal sealed class PartsKey(string key) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", key);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Another vendor's wire, its own: what a wire faked for one provider never takes.</summary>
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

    private static (ServiceProvider Services, VendorWire Wire) Compose(Action<ProviderOptions>? options = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<PartsApi>(http => http.BaseAddress = new Uri("https://parts.test/v2/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            options?.Invoke(o);
        }).AddHttpMessageHandler(() => new PartsKey(Secret));
        more?.Invoke(services);
        var wire = services.AddLeveeVendorWire("parts");
        return (services.BuildServiceProvider(), wire);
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
        Assert.Equal(("order-7:p-1", "order-7:p-1", AdapterOperation.Name), (sent.Key, sent.Header("Idempotency-Key"), sent.Operation));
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
        Assert.Equal(["order-7:p-1", "order-7:p-1", "order-7:p-1"], wire.Sent.Select(s => s.Key));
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

    [Fact]
    public async Task Only_its_providers_client_is_faked()
    {
        var rates = new RatesTransport();
        var (services, wire) = Compose(more: s => s.AddLeveeProvider<RatesApi>(http => http.BaseAddress = new Uri("https://rates.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => rates));
        await using var _ = services;

        var rate = await services.GetRequiredService<RatesApi>().RateAsync(Ct);

        Assert.Equal(0.05m, rate.Value.Rate);
        Assert.Equal(1, rates.Sent);
        Assert.Empty(wire.Sent);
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
