using Levee;

namespace Examples.Application;

public sealed record Zip3(string Value);

public sealed record HomePrice(Zip3 Area, decimal Median);

// begin-snippet: port
// What's needed, not where it comes from: a setting names the adapter, never inferred.
[Port(SelectedBy = "Providers:HomePrices")]
public interface IHomePrices
{
    Task<Result<HomePrice>> FindAsync(Zip3 area, CancellationToken ct);
}
// end-snippet
