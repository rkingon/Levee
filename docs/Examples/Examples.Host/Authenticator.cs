using Examples.Contracts;
using Levee.Identity;
using Microsoft.AspNetCore.Identity;

namespace Examples.Host;

internal static class Authenticators
{
    // An app whose passwords are followed by an authenticator app's code, once a person has set one up.
    public static void AddAuthenticatorSecondFactor(this WebApplicationBuilder builder)
    {
        // begin-snippet: authenticator-second-factor
        // A password, then the code the person's authenticator app shows, for an account that set one up; one that hasn't is
        // sent an email code instead, and setting one up is the app's own page (AuthenticatorEnrollment).
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
            .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
            .Passwords(secondFactor: true)
            .SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider)));
        builder.Services.AddScoped<AuthenticatorEnrollment>();
        // end-snippet
    }
}
