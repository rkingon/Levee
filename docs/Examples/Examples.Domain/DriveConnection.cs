using Levee;

namespace Examples.Domain;

// begin-snippet: consent-root
// A tenant member's Acme Drive, by their consent: the grant is Levee's, and so are its tokens and each consent begun, kept
// sealed in Levee's store, never on this row. It's the member's alone.
public sealed class DriveConnection : IAggregateRoot
{
    private DriveConnection(Guid id, string tenant, string member)
    {
        Id = id;
        Tenant = tenant;
        Member = member;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Member { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public uint Version { get; private set; }

    public static DriveConnection Start(Guid id, string tenant, string member) => new(id, tenant, member);

    public bool Belongs(string member) => Member == member;
}
// end-snippet
