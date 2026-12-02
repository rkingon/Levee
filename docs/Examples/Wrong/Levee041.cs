// fires: LEVEE041
// role: Application
using Examples.Contracts;
using Levee;

namespace Examples.Wrong.Levee041;

// begin-snippet: levee041-wrong
internal sealed class NoteSummaryHandler(INoteCounts counts) : IOperationHandler<NoteSummary, NoteSummaryView>
{
    public async Task<Result<NoteSummaryView>> HandleAsync(NoteSummary operation, OperationContext context, CancellationToken ct) =>
        new NoteSummaryView(await counts.CountWrittenByAsync(context.Principal.Subject, ct));
}
// end-snippet

public interface INoteCounts
{
    Task<int> CountWrittenByAsync(string subject, CancellationToken ct);
}
