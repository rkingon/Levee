using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class OpenAccountHandler : IOperationHandler<OpenAccount, Unit>
{
    // Its caller is the account's owner already: what every new account starts with is written here, or nothing is.
    public Task<Result<Unit>> HandleAsync(OpenAccount operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}
