using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: mail-provider
// A message is one act at the vendor, held to the key it's sent with.
[Provider("acme_mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Drop)]
internal sealed class AcmeMailApi(ProviderClient<AcmeMailApi> acme)
{
    [ProviderAction("messages.send", Acts.ByKey)]
    public Task<Result<Unit>> SendAsync(AcmeMessage message, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(sendId), ct);
}

internal sealed record AcmeMessage(string Account, string Subject, string Text, string? To);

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
    internal static void AddAcmeMail(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeMailApi>(http => http.BaseAddress = new Uri(configuration["AcmeMail:Url"] ?? "https://mail.acme.example/"),
            options => configuration.GetSection("AcmeMail:Calls").Bind(options));
}
