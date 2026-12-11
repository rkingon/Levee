using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: caller-addresses-handler
internal sealed class ProfileContactHandler(ICallerAddresses addresses) : IOperationHandler<ProfileContact, ProfileContactView>
{
    public async Task<Result<ProfileContactView>> HandleAsync(ProfileContact operation, OperationContext context, CancellationToken ct)
    {
        var mine = await addresses.MineAsync(ct);
        var email = mine.FirstOrDefault(a => a.Kind == AddressKind.Email);
        return new ProfileContactView(mine.FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address, email?.Address,
            email?.Verification == AddressVerification.Confirmed);
    }
}
// end-snippet

// begin-snippet: address-holder-handler
internal sealed class AddressHolderHandler(IAddressHolders holders) : IOperationHandler<AddressHolder, AddressHolderView>
{
    public async Task<Result<AddressHolderView>> HandleAsync(AddressHolder operation, OperationContext context, CancellationToken ct) =>
        new AddressHolderView(await holders.HolderAsync(operation.Address, ct));
}
// end-snippet
