namespace Levee.Identity;

/// <summary>
/// An OpenID Connect provider the app supplies as it runs (a tenant's, from its own table), as the Host makes it from what the
/// app's read answered (<see cref="SignInMethods.ExternalLogins{TScheme, TAnswer}(Func{string, TScheme}, Func{TAnswer, ExternalScheme})"/>):
/// signed in with by the authorization code flow and PKCE, its logins kept under <see cref="Name"/>, its provider sending the
/// browser back to <c>/signin-external/{Name}</c> under the Host's address, the redirect URI registered there.
/// </summary>
/// <param name="Name">
/// The scheme's name, one provider's for good: a login is found by it and the provider's subject, so a provider replaced, or
/// one deleted and added again, takes a new name (the provider's own row id, never the tenant's alone). Lower-case letters,
/// digits, <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 64: it's a segment of its callback's path. A
/// tenant's own provider is named <see cref="SchemeName.Of"/>, its tenant's partition and its row's id, and its reads are
/// sent held to that partition.
/// </param>
/// <param name="DisplayName">What the sign-in pages call it: "Acme's single sign-on".</param>
/// <param name="Authority">
/// The provider's issuer, written exactly as its tokens name it (<c>iss</c>), trailing slash and all: its discovery document is
/// at <c>.well-known/openid-configuration</c> under it, and a token naming any other issuer is refused. https. A name's logins
/// are this issuer's for good.
/// </param>
/// <param name="ClientId">The app's client id at the provider.</param>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "A [Credential] record (string Issuer, [property: Secret] string Secret) as Sealed<T>? on the provider's row, keyed by its Guid: a tenant's own row in a table isolated by the tenant, its scheme named SchemeName.Of(tenant, providerId) so the secret is read in the tenant's scope (a row every scope shares, the Guid alone); services.AddLeveeSchemeSecrets<YourRoot, YourCredential>(r => r.Client, c => c.Issuer, c => c.Secret) in Composition; the Host's answer new ExternalScheme(...) { Confidential = true }. Never the secret in a read's answer.",
    Index = "a tenant's provider's secret: `AddLeveeSchemeSecrets<TRoot, TCredential>`",
    Doc = "docs/sign-in.md#Its client secret")]
public sealed record ExternalScheme(string Name, string DisplayName, Uri Authority, string ClientId)
{
    /// <summary>
    /// Whether the app is a confidential client there: its client secret, sealed on the provider's row
    /// (<see cref="LeveeIdentityServiceCollectionExtensions.AddLeveeSchemeSecrets{TRoot, TCredential}"/>), is sent with the code's
    /// redemption, and nowhere else. Its <see cref="Name"/> then carries that row's key: <see cref="SchemeName.Of"/>'s, the
    /// tenant's own row read in its partition; or the key alone, a <see cref="Guid"/> as <c>"D"</c> writes it, a row every scope shares.
    /// False, the default: a public client, PKCE alone.
    /// </summary>
    public bool Confidential { get; init; }

    /// <summary>The partition a login of this scheme is provisioned in (<see cref="SignInMethods.Provisions{TOperation}"/>); null for none.</summary>
    internal string? Partition { get; private init; }

    /// <summary>Whether a login no account holds makes one (or keeps the guest's) without asking "new here, or add to an account?".</summary>
    internal bool NewWithoutAsking { get; private init; }

    /// <summary>
    /// This scheme, its logins provisioned in <paramref name="partition"/> (a tenant's, as its own operations are scoped): the
    /// app's write <see cref="SignInMethods.Provisions{TOperation}"/> names is sent there once for each account and login,
    /// at the first sign-in after Levee attaches it. With <paramref name="newWithoutAsking"/>, a person whose login no account
    /// holds is never asked "new here, or add to an account?": their first sign-in makes a new account, or keeps the guest
    /// on that browser, as "new here" does. Adding the login to an account they have stays theirs to do from that account.
    /// </summary>
    public ExternalScheme ProvisionedIn(string partition, bool newWithoutAsking = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        if (partition.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"{partition} isn't a partition: a key holding '{WorkScope.PartitionSeparator}' names a scope within one.", nameof(partition));
        }
        return this with { Partition = partition, NewWithoutAsking = newWithoutAsking };
    }
}
