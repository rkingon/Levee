using Levee.Client;

namespace Levee.Fixtures.Tally.Client;

/// <summary>What a staff console sends of the tally's, through the catalog its contracts publish.</summary>
public static class TallyConsole
{
    public static Task<Result<long>> CountAsync(HttpClient http, string tenant, CancellationToken ct) =>
        new LeveeClient(http, Levee.Fixtures.Tally.Contracts.LeveeCatalog.Catalog).SendAsync(new CountTallyIn(tenant), ct);
}
