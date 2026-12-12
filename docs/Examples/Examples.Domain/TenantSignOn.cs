using Levee;

namespace Examples.Domain;

// begin-snippet: scheme-secret-root
// A tenant's client at its own provider: the issuer it was entered for sealed beside the secret, so a provider changed
// without the secret entered again sends it nowhere.
[Credential]
public sealed partial record SignOnClient(string Issuer, [property: Secret] string Secret);

// A tenant's single sign-on provider, its key the scheme's name: a provider replaced is a row of its own. Its table is one
// every scope shares (ShareAcrossScopes), as the scheme's read is of no one's scope; its tenant is a column the app's writes keep.
public sealed class TenantSignOn : IAggregateRoot
{
    private TenantSignOn(Guid id, string tenant, string issuer, string clientId)
    {
        Id = id;
        Tenant = tenant;
        Issuer = issuer;
        ClientId = clientId;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Issuer { get; private set; }

    public string ClientId { get; private set; }

    public Sealed<SignOnClient>? Client { get; private set; }

    public uint Version { get; private set; }

    public static TenantSignOn Add(Guid id, string tenant, string issuer, string clientId) => new(id, tenant, issuer, clientId);

    public void EnterSecret(string secret) => Client = Sealed.Of(new SignOnClient(Issuer, secret));
}
// end-snippet
