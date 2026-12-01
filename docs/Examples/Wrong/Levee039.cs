// fires: LEVEE039
// role: Application
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.Configuration;

namespace Examples.Wrong.Levee039;

// begin-snippet: levee039-wrong
internal sealed class GetTrialOfferHandler(IConfiguration configuration) : IOperationHandler<GetTrialOffer, TrialOfferView>
{
    public Task<Result<TrialOfferView>> HandleAsync(GetTrialOffer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<TrialOfferView>>(new TrialOfferView(int.Parse(configuration["Trials:Days"] ?? "14"), null));
}
// end-snippet
