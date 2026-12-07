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
    [ProviderAction("prices.find", Acts.Reads)]
    public Task<Result<AcmePrice>> PriceAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmePrice>(ProviderRequest.Get($"prices/{Uri.EscapeDataString(zip3)}"), ct);
}

internal sealed record AcmePrice(string Zip3, decimal MedianPrice);
// end-snippet

// begin-snippet: provider-adapter
// The anti-corruption layer: the app's value in, the vendor's record mapped into the app's own type.
[Adapter("acme")]
internal sealed class AcmeHomePrices(AcmeApi acme) : IHomePrices
{
    public async Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct) =>
        (await acme.PriceAsync(area.Value, ct)).Bind<HomePrice>(price => price.MedianPrice > 0
            ? new HomePrice(area, price.MedianPrice)
            : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Acme answered a median price of zero."));
}
// end-snippet

// begin-snippet: provider-settings
// Acme's address and key, its schema: checked with every setting as the Host starts, and asked for only where
// Providers:HomePrices chooses Acme. The key is a secret, so it prints as one and no committed file may set it (LEVEE037).
[Settings("Acme", Adapter = typeof(AcmeHomePrices))]
internal sealed partial record AcmeSettings(Uri Url, [property: Secret] string Key);
// end-snippet

internal static class AcmeSetup
{
    // begin-snippet: provider-setup
    // Called by the project's generated registration wherever the app composes (LEVEE118).
    [AdapterSetup]
    internal static void AddAcme(IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<AcmeKey>();
        services.AddLeveeProvider<AcmeApi, AcmeSettings>(settings => settings.Url, options => configuration.GetSection("Acme:Calls").Bind(options))
            .AddHttpMessageHandler<AcmeKey>();
    }
    // end-snippet
}

// begin-snippet: provider-key
// Every attempt's authentication, from the settings record: never read from the configuration where it's sent.
internal sealed class AcmeKey(AcmeSettings settings) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", settings.Key);
        return base.SendAsync(request, cancellationToken);
    }
}
// end-snippet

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
}

[Provider("acme_quotes", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeQuotesApi(ProviderClient<AcmeQuotesApi> acme)
{
    // begin-snippet: provider-billed
    [ProviderAction("prices.quote", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<AcmePrice>> QuoteAsync(string zip3, CancellationToken ct) =>
        acme.SendAsync<AcmePrice>(ProviderRequest.Get($"quotes/{Uri.EscapeDataString(zip3)}"), ct);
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

[Provider("acme_pay", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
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
