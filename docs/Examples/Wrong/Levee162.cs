// fires: LEVEE162
// role: Application
using Examples.Contracts;
using Levee;

namespace Examples.Wrong.Levee162;

// begin-snippet: levee162-wrong
internal sealed class NoteSummaryHandler(ICallerAddresses addresses) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView((await addresses.MineAsync(ct)).Count);
}
// end-snippet
