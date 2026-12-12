namespace Levee.Identity;

/// <summary>
/// An OpenID Connect provider the app supplies as it runs (a tenant's, from its own table), as the Host makes it from what the
/// app's read answered (<see cref="SignInMethods.ExternalLogins{TScheme, TAnswer}(Func{string, TScheme}, Func{TAnswer, ExternalScheme})"/>):
/// signed in with by the authorization code flow and PKCE, its logins kept under <see cref="Name"/>, its provider sending the
/// browser back to <c>/signin-external/{Name}</c> under the Host's address, the redirect URI registered there.
/// </summary>
/// <param name="Name">
/// The scheme's name, one provider's for good: a login is found by it and the provider's subject, so a provider replaced, or
/// one deleted and added again, takes a new name (the provider's own row id, never the tenant's). Lower-case letters, digits,
/// <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 64: it's a segment of its callback's path.
/// </param>
/// <param name="DisplayName">What the sign-in pages call it: "Acme's single sign-on".</param>
/// <param name="Authority">
/// The provider's issuer, written exactly as its tokens name it (<c>iss</c>), trailing slash and all: its discovery document is
/// at <c>.well-known/openid-configuration</c> under it, and a token naming any other issuer is refused. https. A name's logins
/// are this issuer's for good.
/// </param>
/// <param name="ClientId">The app's client id at the provider.</param>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "A [Credential] record (string Issuer, [property: Secret] string Secret) as Sealed<T>? on the provider's root, its key the scheme's name; services.AddLeveeSchemeSecrets<YourRoot, YourCredential>(r => r.Client, c => c.Issuer, c => c.Secret) in Composition; the Host's answer new ExternalScheme(...) { Confidential = true }. Never the secret in a read's answer.",
    Index = "a tenant's provider's secret: `AddLeveeSchemeSecrets<TRoot, TCredential>`",
    Doc = "docs/sign-in.md#Its client secret")]
public sealed record ExternalScheme(string Name, string DisplayName, Uri Authority, string ClientId)
{
    /// <summary>
    /// Whether the app is a confidential client there: its client secret, sealed on the provider's row
    /// (<see cref="LeveeIdentityServiceCollectionExtensions.AddLeveeSchemeSecrets{TRoot, TCredential}"/>), is sent with the code's
    /// redemption, and nowhere else. Its <see cref="Name"/> is then that row's key, a <see cref="Guid"/> as <c>"D"</c> writes it.
    /// False, the default: a public client, PKCE alone.
    /// </summary>
    public bool Confidential { get; init; }
}
