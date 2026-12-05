using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class RecordContentPublishedHandler : IOperationHandler<RecordContentPublished, Unit>
{
    // Commits with the write's audit record, so a delivery that rolls back records nothing.
    public Task<Result<Unit>> HandleAsync(RecordContentPublished operation, OperationContext context, CancellationToken ct)
    {
        context.Track(new ContentPublished(operation.Document, operation.Type));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}
