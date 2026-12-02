using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class PullCreditHandler : IOperationHandler<PullCredit, CreditPulled>
{
    public Task<Result<CreditPulled>> HandleAsync(PullCredit operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<CreditPulled>>(new CreditPulled(operation.Applicant, operation.TaxId.Digits()[5..]));
}
