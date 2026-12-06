using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>A person's confirmed email and phone number, as Identity keeps them: never one given and not proved.</summary>
internal sealed class IdentityVerifiedAddresses(UserManager<IdentityUser> users) : IVerifiedAddresses
{
    public async Task<IReadOnlyList<string>> OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.FindByIdAsync(request.Subject) is not { } user)
        {
            return [];
        }
        List<string> confirmed = [];
        if (user is { EmailConfirmed: true, Email: { Length: > 0 } email })
        {
            confirmed.Add(email);
        }
        if (user is { PhoneNumberConfirmed: true, PhoneNumber: { Length: > 0 } phone })
        {
            confirmed.Add(phone);
        }
        return confirmed;
    }
}
