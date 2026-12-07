using Levee;

namespace Examples.Application;

public sealed record Zip3(string Value);

public sealed record ShippingRate(Zip3 Area, decimal Cost);

// begin-snippet: port
// What's needed, not where it comes from: a setting names the adapter, never inferred.
[Port(SelectedBy = "Providers:ShippingRates")]
public interface IShippingRates
{
    Task<Result<ShippingRate>> FindAsync(Zip3 area, CancellationToken ct);
}
// end-snippet
