// fires: LEVEE207
// role: Adapter
using Levee;
using Levee.Http;

namespace Examples.Wrong.Levee207;

// begin-snippet: levee207-wrong
// Wrong: Development reaches the vendor itself, and nothing says why no stand-in, sandbox or emulator would do.
[Provider("acme_values", Dev = DevUses.Real)]
internal sealed class AcmeValuesApi(ProviderClient<AcmeValuesApi> values)
{
    [ProviderAction("values.estimate", Acts.Reads)]
    public Task<Result<AcmeEstimate>> EstimateAsync(string address, CancellationToken ct) =>
        values.SendAsync<AcmeEstimate>(ProviderRequest.Get("estimates").WithQuery("address", address), ct);
}
// end-snippet

internal sealed record AcmeEstimate(decimal Value);
