using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: cached-read-handler
internal sealed class NoteSummaryHandler(INoteCounts counts) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView(await counts.CountAsync(ct));
}
// end-snippet
