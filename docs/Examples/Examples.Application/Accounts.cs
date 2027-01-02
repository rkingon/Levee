using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class OpenAccountHandler : IOperationHandler<OpenAccount, Unit>
{
    // Its caller is the account's owner already: what every new account starts with is written here, or nothing is.
    public Task<Result<Unit>> HandleAsync(OpenAccount operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

// begin-snippet: own-account-close-handler
internal sealed class CloseAccountHandler(IMemberships memberships) : IOperationHandler<CloseAccount, Unit>
{
    // Levee's rows of the account and the app's end together: what the migrations declare removed or kept is finished before the
    // commit, and a table left undeclared with rows fails the write. Under a parent it's refused (scope.partition_held).
    public Task<Result<Unit>> HandleAsync(CloseAccount operation, OperationContext context, CancellationToken ct) => memberships.EndAsync(ct);
}
// end-snippet

// begin-snippet: own-account-delete-handler
internal sealed class DeleteAccountHandler(IMemberships memberships, ICallerAccount account) : IOperationHandler<DeleteAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeleteAccount operation, OperationContext context, CancellationToken ct)
    {
        // What the app keeps of them (ICallerAddresses.MineAsync onto a kept row) is read before this, while the account is theirs.
        if (await memberships.EndAsync(ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        // Either order: their other memberships go too, and the last owner of another partition or organization rolls it all back.
        await account.EndAsync(ct);
        return Unit.Value;
    }
}
// end-snippet
