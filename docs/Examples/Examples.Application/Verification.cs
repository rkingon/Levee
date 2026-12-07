using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class VerifyIdentityHandler : IOperationHandler<VerifyIdentity, IdentityVerified>
{
    public Task<Result<IdentityVerified>> HandleAsync(VerifyIdentity operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IdentityVerified>>(new IdentityVerified(operation.Person, operation.TaxId.Digits()[5..]));
}
