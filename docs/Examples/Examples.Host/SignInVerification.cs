using Examples.Contracts;
using Levee.Identity;

namespace Examples.Host;

internal static class SignInVerification
{
    // An app whose text codes are its vendor's, its emailed ones Levee's.
    public static void AddVendorTextCodes(this WebApplicationBuilder builder)
    {
        // begin-snippet: vendor-codes
        // A text's code is the vendor's, made and checked there; an email's is Levee's. Each channel says its own.
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
            .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
            .SmsCodes(ask => new SendSignInVerification(ask.Id, ask.Address),
                tried => new CheckSignInVerification(tried.Id, tried.Reference, tried.Code))));
        // end-snippet
    }
}
