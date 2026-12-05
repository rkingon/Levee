using Levee;

namespace Examples.Domain;

/// <summary>A tenant's own client at Acme's ledger, as Acme issued it.</summary>
[Credential]
public sealed partial record AcmeLedgerClient(string ClientId, [property: Secret] string Secret);

// begin-snippet: connection-root
// A tenant's own Acme account: its key sealed on this row, opened only by the adapter that sends it, named on every send as
// this connection. Moved to another tenant, it'd keep its key, so a connection is never moved: the other tenant connects its own.
public sealed class TenantConnection : IAggregateRoot
{
    private TenantConnection(Guid id, string tenant, Sealed<AcmeAccount> account)
    {
        Id = id;
        Tenant = tenant;
        Account = account;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<AcmeAccount> Account { get; private set; }

    public Sealed<AcmeLedgerClient>? LedgerClient { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static TenantConnection Connect(Guid id, string tenant, AcmeAccount account) => new(id, tenant, Sealed.Of(account));

    // Acme issued another key: the old one is gone with this write.
    public void Rotate(AcmeAccount account) => Account = Sealed.Of(account);

    public void UseLedgerClient(AcmeLedgerClient client) => LedgerClient = Sealed.Of(client);

    public void Disable() => Enabled = false;
}
// end-snippet
