// fires: LEVEE208
// role: Adapter
using Levee;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Wrong.Levee208;

public sealed record AcmeText(string To, string Body);

[Provider("acme_texts", Dev = DevUses.Drop)]
public sealed class AcmeTextsApi(ProviderClient<AcmeTextsApi> acme)
{
    [ProviderAction("texts.send", Acts.ByKey)]
    public Task<Result<Unit>> SendAsync(AcmeText text, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("texts", text).WithIdempotencyKey(sendId), ct);
}

public static class AcmeTextsSetup
{
    // begin-snippet: levee208-wrong
    // A capture for an action that isn't declared a delivery: nothing says SendAsync delivers, so nothing is captured.
    public static void AddAcmeTexts(IServiceCollection services) =>
        services.AddLeveeDelivery<AcmeTextsApi, AcmeText>(nameof(AcmeTextsApi.SendAsync), text => new DevDelivery([text.To]) { Text = text.Body });
    // end-snippet
}
