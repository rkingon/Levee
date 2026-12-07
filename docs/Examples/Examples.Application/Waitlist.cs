using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class JoinWaitlistHandler : IOperationHandler<JoinWaitlist, Unit>
{
    public Task<Result<Unit>> HandleAsync(JoinWaitlist operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<Unit>.Success(Unit.Value));
}
