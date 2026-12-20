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

// begin-snippet: authenticator-enrollment
// The app's page in the Host where a signed-in person sets up their authenticator app, over Identity's own store: the shared
// key shown (and its otpauth URI, which the page draws as a QR code), then the first code it shows confirms it.
internal sealed class AuthenticatorEnrollment(UserManager<IdentityUser> users, IUserStore<IdentityUser> store)
{
    /// <summary>The key to enter, or null once one is set up: a set-up key is never shown again, nor replaced here.</summary>
    public async Task<(string Key, Uri Uri)?> ShowAsync(IdentityUser user)
    {
        if (await users.GetTwoFactorEnabledAsync(user))
        {
            return null;
        }
        // One waiting from an earlier visit is shown again, so a page left half-way goes on. Kept through the store, which moves
        // no security stamp: Levee asks for it only once two-factor is enabled, so until then it signs no one in.
        if (await users.GetAuthenticatorKeyAsync(user) is not { Length: > 0 } key)
        {
            key = users.GenerateNewAuthenticatorKey();
            await ((IUserAuthenticatorKeyStore<IdentityUser>)store).SetAuthenticatorKeyAsync(user, key, CancellationToken.None);
        }
        // Written over the account as it was read, even with nothing new: Identity refuses it once another request has changed
        // the account since (enabled it), so a key in use is never shown.
        if (!(await users.UpdateAsync(user)).Succeeded)
        {
            return null;
        }
        var account = Uri.EscapeDataString(await users.GetUserNameAsync(user) ?? user.Id);
        return (key, new Uri($"otpauth://totp/Examples:{account}?secret={key}&issuer=Examples&digits=6"));
    }

    /// <summary>
    /// Whether <paramref name="code"/>, from the app the key was entered in, set it up. Enabling it moves the account's stamp, so
    /// every sign-in of the account ends, this one too, and the person signs in again: their password, then this code.
    /// </summary>
    public async Task<bool> ConfirmAsync(IdentityUser user, string code) =>
        !await users.GetTwoFactorEnabledAsync(user)
        && await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code.Replace(" ", "", StringComparison.Ordinal))
        && (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded;
}
// end-snippet
