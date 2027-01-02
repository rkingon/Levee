using System.Net;
using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: provider-client
// The vendor's API as the vendor writes it: each action declared once, by what it does there.
[Provider("acme", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeApi(ProviderClient<AcmeApi> acme)
{
    [ProviderAction("rates.find", Acts.Reads)]
    public Task<Result<AcmeRate>> RateAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmeRate>(ProviderRequest.Get($"rates/{Uri.EscapeDataString(zip3)}"), ct);
}

internal sealed record AcmeRate(string Zip3, decimal Cost);
// end-snippet

// begin-snippet: provider-standin
// Acme in Development: each action answered as Acme would answer it, back through the provider's pipeline (its retries,
// records and logs), so no handler asks which environment it's in.
[StandIn(typeof(AcmeApi))]
internal sealed class AcmeStandIn : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => request.Path switch
    {
        "rates/000" => Vendor.NotFound(),
        var path => new AcmeRate(path["rates/".Length..], 4.95m),
    };
}

// Another answer a run chooses, with no code changed: dotnet levee dev --scenario acme=rate_limited.
[StandIn(typeof(AcmeApi), Scenario = "rate_limited")]
internal sealed class AcmeRateLimited : IAcmeApiStandIn
{
    public StandInAnswer<AcmeRate> Rate(StandInRequest request) => Vendor.RateLimited(TimeSpan.FromSeconds(30));
}
// end-snippet

// begin-snippet: provider-adapter
// The anti-corruption layer: the app's value in, the vendor's record mapped into the app's own type.
[Adapter("acme")]
internal sealed class AcmeShippingRates(AcmeApi acme) : IShippingRates
{
    public async Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct) =>
        (await acme.RateAsync(area.Value, ct)).Bind<ShippingRate>(rate => rate.Cost > 0
            ? new ShippingRate(area, rate.Cost)
            : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Acme answered a rate of zero."));
}
// end-snippet

// begin-snippet: provider-settings
// Acme's address, and its key: each checked as the Host starts, and asked for only where Providers:ShippingRates chooses
// Acme. The key is Acme's alone (KeyOf), under the same section (Acme:Key), read by Levee for the sends that reach Acme, so
// Development, which answers Acme with its stand-in, never asks for it. A secret, it prints as one and no committed file may
// set it (LEVEE037).
[Settings("Acme", Adapter = typeof(AcmeShippingRates))]
internal sealed record AcmeSettings(Uri Url);

[Settings("Acme", KeyOf = typeof(AcmeApi), Adapter = typeof(AcmeShippingRates))]
internal sealed partial record AcmeKey([property: Secret] string Key);
// end-snippet

internal static class AcmeSetup
{
    // begin-snippet: provider-setup
    // Called by the project's generated registration wherever the app composes (LEVEE118).
    [AdapterSetup]
    internal static void AddAcme(IServiceCollection services, IConfiguration configuration)
    {
        services.AddLeveeProvider<AcmeApi, AcmeSettings>(settings => settings.Url, options => configuration.GetSection("Acme:Calls").Bind(options))
            // Every attempt that reaches Acme carries its key, read by Levee from the record as the attempt leaves: no handler.
            .AddLeveeKey(ProviderKey.Bearer<AcmeKey>(key => key.Key));
    }
    // end-snippet
}

[Provider("acme_parts", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmePartsApi(ProviderClient<AcmePartsApi> acme)
{
    // begin-snippet: provider-read
    [ProviderAction("parts.find", Acts.Reads)]
    public Task<Result<AcmePart?>> FindAsync(string number, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmePart>().Map<AcmePart?>(p => p),
            HttpStatusCode.NotFound => Result<AcmePart?>.Success(null),
            HttpStatusCode.UnprocessableEntity => reply.Read<AcmeRefusal>().Bind<AcmePart?>(r => r.Code == "discontinued"
                ? Error.Validation("parts.discontinued", "That part isn't made any more.")
                : reply.Unexpected($"a refusal Acme doesn't document, {r.Code}")),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet

    // begin-snippet: provider-bytes
    // A part's drawing is a PDF, no record: read as the bytes Acme sent, held to the media type asked for.
    [ProviderAction("parts.drawing", Acts.Reads)]
    public Task<Result<byte[]>> DrawingAsync(string number, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Get($"parts/{Uri.EscapeDataString(number)}/drawing").WithHeader("Accept", "application/pdf"), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Bytes("application/pdf"),
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet
}

[Provider("acme_quotes", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmeQuotesApi(ProviderClient<AcmeQuotesApi> acme)
{
    // begin-snippet: provider-billed
    [ProviderAction("prices.quote", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<AcmeRate>> QuoteAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmeRate>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(zip3)}"), ct);
    // end-snippet
}

internal static class AcmePartsSetup
{
    [AdapterSetup]
    internal static void AddAcmeParts(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmePartsApi>(http => http.BaseAddress = new Uri(configuration["AcmeParts:Url"] ?? "https://api.acme.example/"));
}

internal sealed record AcmePart(string Number, string Name);

internal sealed record AcmeRefusal(string Code);

// begin-snippet: provider-standin-wire
// An action read by its own read is answered as the wire carries it, a status and its record, and that read takes it.
[StandIn(typeof(AcmePartsApi))]
internal sealed class AcmePartsStandIn : IAcmePartsApiStandIn
{
    public StandInAnswer Find(StandInRequest request) => request.Path switch
    {
        "parts/OLD-1" => Vendor.Refuses(HttpStatusCode.UnprocessableEntity, new AcmeRefusal("discontinued")),
        "parts/NONE" => Vendor.NotFound(),
        var path => StandInAnswer.Json(HttpStatusCode.OK, new AcmePart(path["parts/".Length..], "Gasket")),
    };

    public StandInAnswer Drawing(StandInRequest request) => StandInAnswer.Body(HttpStatusCode.OK, "application/pdf", "%PDF-1.7\n"u8.ToArray());
}
// end-snippet

[Provider("acme_pay", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmePayApi(ProviderClient<AcmePayApi> acme)
{
    // begin-snippet: key-send
    // The send id the job's operation hands the port, passed on by the adapter as handed: every method it's carried by marks it.
    [ProviderAction("charges.create", Acts.ByKey)]
    public Task<Result<AcmeCharge>> ChargeAsync(AcmeChargeRequest charge, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeCharge>(ProviderRequest.Post("charges", charge).WithIdempotencyKey(sendId), ct);
    // end-snippet

    // begin-snippet: provider-key-query
    // Acme's refunds read their key from the query: Levee puts it there.
    [ProviderAction("refunds.create", Acts.ByKey, KeyQuery = "idempotency_key")]
    public Task<Result<AcmeRefund>> RefundAsync(string charge, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeRefund>(ProviderRequest.Post($"charges/{Uri.EscapeDataString(charge)}/refunds").WithIdempotencyKey(sendId), ct);
    // end-snippet

    // begin-snippet: provider-key-member
    // Acme's transfers read their key from the body's request_id: the body carries it, the key WithIdempotencyKey is handed.
    [ProviderAction("transfers.create", Acts.ByKey, KeyMember = "request_id")]
    public Task<Result<AcmeTransfer>> TransferAsync(string account, decimal amount, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeTransfer>(ProviderRequest.Post("transfers", new AcmeTransferRequest(account, amount, sendId)).WithIdempotencyKey(sendId), ct);
    // end-snippet

    [ProviderAction("cards.delete", Acts.Idempotently)]
    public Task<Result<Unit>> DeleteCardsAsync(string owner, CancellationToken ct) =>
        acme.SendAsync(ProviderRequest.Delete($"cards/{Uri.EscapeDataString(owner)}"), reply => reply.Status switch
        {
            HttpStatusCode.NoContent or HttpStatusCode.NotFound => Result<Unit>.Success(Unit.Value), // gone, whoever removed it
            _ => reply.Unexpected(),
        }, ct);
}

internal sealed record AcmeChargeRequest(string Customer, decimal Amount);

internal sealed record AcmeCharge(string Id);

internal sealed record AcmeRefund(string Id);

internal sealed record AcmeTransferRequest(string Account, decimal Amount, string RequestId);

internal sealed record AcmeTransfer(string Id);

// begin-snippet: send-id-adapter
// The adapter passes on the send id its port's method marks, as handed, to the action that keys on it.
[Adapter("acme")]
internal sealed class AcmePayments(AcmePayApi acme) : IPayments
{
    public async Task<Result<Unit>> ChargeAsync(Guid subscription, decimal amount, string sendId, CancellationToken ct) =>
        (await acme.ChargeAsync(new AcmeChargeRequest(subscription.ToString(), amount), sendId, ct)).Map(_ => Unit.Value);
}
// end-snippet

[Adapter("acme")]
internal sealed class AcmeSavedCards(AcmePayApi acme) : ISavedCards
{
    public Task<Result<Unit>> ForgetAsync(string account, CancellationToken ct) => acme.DeleteCardsAsync(account, ct);
}

[Settings("AcmePay", Adapter = typeof(AcmePayments))]
internal sealed partial record AcmePaySettings(Uri Url, [property: Secret] string Key);

internal static class AcmePaySetup
{
    [AdapterSetup]
    internal static void AddAcmePay(IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<AcmePayKey>();
        services.AddLeveeProvider<AcmePayApi, AcmePaySettings>(settings => settings.Url, options => configuration.GetSection("AcmePay:Calls").Bind(options))
            .AddHttpMessageHandler<AcmePayKey>();
    }
}

internal sealed class AcmePayKey(AcmePaySettings settings) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", settings.Key);
        return base.SendAsync(request, cancellationToken);
    }
}
