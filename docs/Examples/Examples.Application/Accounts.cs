using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface IAgreements : IRepository<Agreement>
{
    void Add(Agreement agreement);

    Task<Agreement?> FindAsync(string account, CancellationToken ct);
}

/// <summary>The cards a person saved at the payment vendor, kept there under their account's key.</summary>
[Port(SelectedBy = "Providers:Payments")]
public interface ISavedCards
{
    /// <summary>Every card saved for <paramref name="account"/> removed; none left, or none ever saved, is done.</summary>
    Task<Result<Unit>> ForgetAsync(string account, CancellationToken ct);
}

internal sealed class OpenAccountHandler(IAgreements agreements) : IOperationHandler<OpenAccount, Unit>
{
    // Its caller is the account's owner already: what every new account starts with is written here.
    public Task<Result<Unit>> HandleAsync(OpenAccount operation, OperationContext context, CancellationToken ct)
    {
        agreements.Add(Agreement.Accept(operation.Account, context.Now));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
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
internal sealed class DeleteAccountHandler(ISavedCards cards, ICallerAddresses addresses, IAgreements agreements,
    IMemberships memberships, ICallerAccount account) : IOperationHandler<DeleteAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeleteAccount operation, OperationContext context, CancellationToken ct)
    {
        // Judged before the vendor: a call the ending would refuse (an assistant's, an MCP call, a Host from before) reaches nothing.
        await account.JudgeAsync(ct);
        // The vendor next: a rollback can't undo it, so it's one that's safe to repeat when the write is sent again.
        if (await cards.ForgetAsync(operation.Account, ct) is { IsSuccess: false } failed)
        {
            return failed.Error;
        }
        // What's kept of them is copied while the account still answers: the agreement's table is kept after the ending.
        var phone = (await addresses.MineAsync(ct)).FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address;
        (await agreements.FindAsync(operation.Account, ct))?.Close(phone, context.Now);
        if (await memberships.EndAsync(ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        // Either order: their other memberships go too, and the last owner of another tenant rolls back all but the vendor's act.
        await account.EndAsync(ct);
        return Unit.Value;
    }
}
// end-snippet
