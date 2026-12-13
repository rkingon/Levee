// fires: LEVEE188
// role: Web
// beside: Examples.Billing.Contracts
using Examples.Contracts;
using Levee.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Wrong.Levee188;

internal static class BillingSiteClient
{
    public static void Compose(IServiceCollection services, Uri platform)
    {
        // begin-snippet: levee188-wrong
        // The web references Examples.Billing.Contracts too: its operations would be refused as they're sent.
        services.AddLeveeClient(LeveeCatalog.Catalog, http => http.BaseAddress = platform);
        // end-snippet
    }
}
