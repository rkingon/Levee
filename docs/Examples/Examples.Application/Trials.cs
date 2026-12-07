using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: settings-record
// The settings a handler needs, checked as the Host starts.
[Settings("Trials")]
internal sealed record TrialSettings(int Days, string? Banner = null);
// end-snippet

// begin-snippet: settings-taken
// Taken by constructor, as a port is: never IConfiguration, never IOptions.
internal sealed class GetTrialOfferHandler(TrialSettings trials) : IOperationHandler<GetTrialOffer, TrialOfferView>
{
    public Task<Result<TrialOfferView>> HandleAsync(GetTrialOffer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<TrialOfferView>>(new TrialOfferView(trials.Days, trials.Banner));
}
// end-snippet
