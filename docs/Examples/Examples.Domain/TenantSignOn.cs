using Levee;

namespace Examples.Domain;

// begin-snippet: scheme-secret-root
// A tenant's client at its own provider: the issuer it was entered for sealed beside the secret, so a provider changed
// without the secret entered again sends it nowhere.
[Credential]
public sealed partial record SignOnClient(string Issuer, [property: Secret] string Secret);

// A tenant's single sign-on provider, its own row in a table isolated as each of the tenant's is: its scheme's name is the
// tenant and this row's id (SchemeName.Of), so sign-in reads it, and its secret, in the tenant's scope. A provider replaced
// is a row of its own.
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

    public string Scheme => SchemeName.Of(Tenant, Id);

    public static TenantSignOn Add(Guid id, string tenant, string issuer, string clientId) => new(id, tenant, issuer, clientId);

    // The issuer stays: another is another provider, a row and a scheme of its own, since a name's logins are its issuer's.
    public void UseClient(string clientId) => ClientId = clientId;

    public void EnterSecret(string secret) => Client = Sealed.Of(new SignOnClient(Issuer, secret));
}
// end-snippet
