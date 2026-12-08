using Levee;

namespace Examples.Domain;

// begin-snippet: consent-root
// A tenant member's Acme Drive, by their consent: the grant is Levee's, its tokens kept sealed in Levee's store, never on this
// row. It's the member's alone, and each authorization request is an attempt of theirs, so a callback finishes only the one it began.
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

    public Guid? Attempt { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public uint Version { get; private set; }

    public static DriveConnection Start(Guid id, string tenant, string member, Guid attempt) => new(id, tenant, member) { Attempt = attempt };

    public bool Belongs(string member) => Member == member;

    // Another authorization request, for the same consent: the one before can no longer finish.
    public void Restart(Guid attempt) => Attempt = attempt;

    // The callback's attempt, by the member it belongs to, once.
    public bool Finish(Guid attempt, string member)
    {
        if (Attempt != attempt || !Belongs(member))
        {
            return false;
        }
        Attempt = null;
        return true;
    }
}
// end-snippet
