using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>A pipeline test's verified addresses, for an app whose people sign in with another provider.</summary>
internal static class VerifiedAddresses
{
    public static VerifiedAddressBook Given(IServiceCollection services, string subject)
    {
        // begin-snippet: verified-address-book
        var addresses = services.AddLeveeVerifiedAddressBook(); // in place of the provider's
        addresses.Verify(subject, "bo@example.test");          // an AcceptInvitation sent as them is matched against it
        addresses.Vouch(subject, "bo@work.example");           // a trusted provider's word, which another may share
        // end-snippet
        return addresses;
    }
}
