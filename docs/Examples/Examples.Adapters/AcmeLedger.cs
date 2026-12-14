using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: provider-client-credentials
// Sent with the token Levee had for the app's client: the action carries no credential of its own.
[Provider("acme_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Off)]
internal sealed class AcmeLedgerApi(ProviderClient<AcmeLedgerApi> ledger)
{
    [ProviderAction("balances.find", Acts.Reads)]
    public Task<Result<AcmeBalance>> BalanceAsync(string account, CancellationToken ct) =>
        ledger.SendAsync<AcmeBalance>(ProviderRequest.Get($"accounts/{Uri.EscapeDataString(account)}/balance"), ct);
}

internal sealed record AcmeBalance(decimal Available);
// end-snippet

internal sealed class AcmeLedgers(AcmeLedgerApi acme) : ILedgers
{
    public async Task<Result<decimal>> BalanceAsync(string account, CancellationToken ct) => (await acme.BalanceAsync(account, ct)).Map(b => b.Available);
}

// begin-snippet: provider-client-credentials-setup
// The vendor's addresses and the app's client there, as settings: the secret never printed or committed (LEVEE037).
[Settings("AcmeLedger")]
internal sealed partial record AcmeLedgerSettings(Uri Url, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret);

internal static class AcmeLedgerSetup
{
    // In place of an authentication handler: Levee exchanges the client's credentials for a token, keeps it and has it again.
    [AdapterSetup]
    internal static void AddAcmeLedger(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeLedgerApi, AcmeLedgerSettings>(settings => settings.Url)
            .AddLeveeClientCredentials<AcmeLedgerSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret),
                options => options.Scope = "balances.read");
}
// end-snippet
