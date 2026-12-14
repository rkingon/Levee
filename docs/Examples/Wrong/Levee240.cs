// fires: LEVEE240
// role: Application
using Levee;

namespace Examples.Wrong.Levee240;

public sealed record Exports(bool On);

internal static class Exporting
{
    // begin-snippet: levee240-wrong
    public static Task<Exports> AllowedAsync(IPlans plans, CancellationToken ct) =>
        plans.SettingsAsync<Exports>(ct);
    // end-snippet
}
