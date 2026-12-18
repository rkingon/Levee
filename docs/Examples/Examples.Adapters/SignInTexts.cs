using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// A text is one act at the vendor, held to the key it's sent with, and a delivery: under dotnet levee dev, captured.
[Provider("acme_texts", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeTextsApi(ProviderClient<AcmeTextsApi> acme)
{
    [ProviderAction("texts.send", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<Unit>> SendAsync(AcmeText text, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("texts", text).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeText(string To, string Body);

// Acme Texts' key, its alone: Development captures every text, so a Host there starts without it.
[Settings("AcmeTexts", KeyOf = typeof(AcmeTextsApi))]
internal sealed partial record AcmeTextsKey([property: Secret] string Key);

internal sealed class AcmeTexter(AcmeTextsApi acme) : ITexter
{
    public Task<Result<Unit>> SendAsync(string phone, string text, string key, CancellationToken ct) => acme.SendAsync(new AcmeText(phone, text), key, ct);
}

internal static class AcmeTextsSetup
{
    [AdapterSetup]
    internal static void AddAcmeTexts(IServiceCollection services, IConfiguration configuration)
    {
        services.AddLeveeProvider<AcmeTextsApi>(http => http.BaseAddress = new Uri(configuration["AcmeTexts:Url"] ?? "https://texts.acme.example/"),
                options => configuration.GetSection("AcmeTexts:Calls").Bind(options))
            .AddLeveeKey(ProviderKey.Bearer<AcmeTextsKey>(key => key.Key));
        services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.SendAsync), text => new DevDelivery([text.To]) { Text = text.Body });
    }
}
