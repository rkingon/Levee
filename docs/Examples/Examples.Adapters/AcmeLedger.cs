using System.Text.Json.Serialization;
using Examples.Application;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

// begin-snippet: provider-oauth
// Sent with the connection's token, which Levee has, keeps and refreshes: the action names the connection alone.
[Provider("acme_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeLedgerApi(ProviderClient<AcmeLedgerApi> ledger)
{
    [ProviderAction("balances.find", Acts.Reads)]
    public Task<Result<AcmeBalance>> BalanceAsync(string account, string connection, CancellationToken ct) =>
        ledger.SendAsync<AcmeBalance>(ProviderRequest.Get($"accounts/{Uri.EscapeDataString(account)}/balance").WithCredential(ProviderCredential.OAuth(connection)), ct);
}

internal sealed record AcmeBalance(decimal Available);
// end-snippet

// begin-snippet: provider-oauth-connect
// The Host's consent callback dispatches an operation whose handler calls the port: the code is exchanged here, and the
// grant kept under the operation's scope whatever the operation comes to.
internal sealed class AcmeLedgers(AcmeLedgerApi acme, ProviderGrants<AcmeLedgerApi> grants) : ILedgers
{
    public Task<Result<Unit>> ConnectAsync(string connection, string code, Uri redirectUri, string codeVerifier, CancellationToken ct) =>
        grants.ConnectAsync(connection, code, redirectUri, codeVerifier, ct);

    public async Task<Result<decimal>> BalanceAsync(string connection, string account, CancellationToken ct) =>
        (await acme.BalanceAsync(account, connection, ct)).Map(b => b.Available);
}
// end-snippet

// begin-snippet: provider-oauth-setup
// The vendor's addresses and the app's client there, as settings: the secret never printed or committed (LEVEE037).
[Settings("AcmeLedger")]
internal sealed partial record AcmeLedgerSettings(Uri Url, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret);

internal static class AcmeLedgerSetup
{
    // Each connection's OAuth grant, in place of an authentication handler: Levee exchanges, keeps and refreshes its tokens.
    [AdapterSetup]
    internal static void AddAcmeLedger(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeLedgerApi, AcmeLedgerSettings>(settings => settings.Url)
            .AddLeveeOAuth<AcmeLedgerSettings>(settings => new OAuthClient(settings.TokenUrl, settings.ClientId, settings.ClientSecret),
                oauth => oauth.Grant = OAuthGrant.RefreshToken);
}
// end-snippet
