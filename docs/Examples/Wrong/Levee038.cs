// fires: LEVEE038
// role: Adapter
using Microsoft.Extensions.Caching.Memory;

namespace Examples.Wrong.Levee038;

// begin-snippet: levee038-wrong
internal sealed class AcmeHomePrices(AcmeApi acme, IMemoryCache cache)
{
    public Task<decimal> PriceAsync(string postcode, CancellationToken ct) =>
        cache.GetOrCreateAsync($"price:{postcode}", _ => acme.PriceAsync(postcode, ct))!;
}
// end-snippet

internal sealed class AcmeApi
{
    public Task<decimal> PriceAsync(string postcode, CancellationToken ct) => Task.FromResult(0m);
}
