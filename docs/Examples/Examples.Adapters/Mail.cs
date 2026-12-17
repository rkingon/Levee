using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: mail-provider
// A message is one act at the vendor, held to the key it's sent with, and a delivery: under dotnet levee dev, captured.
[Provider("acme_mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(AcmeMessage message, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeMessage(string Account, string Subject, string Text, string? To);

// Acme Mail's key, its alone: Development captures every message, so a Host there starts without it.
[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi), Adapter = typeof(AcmeMailer))]
internal sealed partial record AcmeMailKey([property: Secret] string Key);

[Adapter("acme")]
internal sealed class AcmeMailer(AcmeMailApi acme) : IMailer
{
    public Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct) =>
        acme.SendAsync(new AcmeMessage(mail.Tenant, mail.Subject, mail.Body, mail.To), key, ct);
}
// end-snippet

internal static class AcmeMailSetup
{
    [AdapterSetup]
    internal static void AddAcmeMail(IServiceCollection services, IConfiguration configuration)
    {
        // begin-snippet: mail-key
        // Its key on each send that reaches Acme Mail, none in Development, which captures every one.
        services.AddLeveeProvider<AcmeMailApi>(http => http.BaseAddress = new Uri(configuration["AcmeMail:Url"] ?? "https://mail.acme.example/"),
                options => configuration.GetSection("AcmeMail:Calls").Bind(options))
            .AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key));
        // end-snippet
        // begin-snippet: mail-capture
        // What the inbox shows of each message, read from the body the action sends; it reads no answer, so none is declared.
        services.AddLeveeDelivery<AcmeMailApi, AcmeMessage>(nameof(AcmeMailApi.SendAsync),
            message => new DevDelivery([message.To ?? message.Account]) { Subject = message.Subject, Text = message.Text });
        // end-snippet
    }
}
