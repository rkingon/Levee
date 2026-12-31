using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters.Billing;

// begin-snippet: platform-client
// Development sends nothing, each call failing as the platform down would: DevUses.Sandbox once Development's settings name
// a test environment of the platform's, or a client it issued for one; dotnet levee dev --real billing for one run.
[Provider("billing", Platform = true, Dev = DevUses.Off)]
internal sealed partial class BillingApi(ProviderClient<BillingApi> platform);

[Settings("Billing")]
internal sealed partial record BillingSettings(Uri Url, Uri TokenUrl);

[Settings("Billing", KeyOf = typeof(BillingApi))]
internal sealed partial record BillingKey(string ClientId, [property: Secret] string ClientSecret);

internal static class BillingSetup
{
    [AdapterSetup]
    internal static void AddBilling(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<BillingApi, BillingSettings>(settings => settings.Url)
            .AddLeveeClientCredentials<BillingSettings, BillingKey>(settings => settings.TokenUrl, key => key.ClientId, key => key.ClientSecret);
}
// end-snippet
