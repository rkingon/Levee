using Levee;

namespace Examples.Domain;

// begin-snippet: inbound-child-root
// A mailbox under a tenant's Acme account, polled on its own: its own aggregate, keyed to the connection by its id and kept in
// the tenant's scope as the connection is, so no tenant's row names another's account.
public sealed class AcmeMailbox : IAggregateRoot
{
    private AcmeMailbox(Guid id, Guid connection, string tenant, string address)
    {
        Id = id;
        Connection = connection;
        Tenant = tenant;
        Address = address;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public Guid Connection { get; private set; }

    public string Tenant { get; private set; }

    public string Address { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static AcmeMailbox Open(Guid id, Guid connection, string tenant, string address) => new(id, connection, tenant, address);

    public void Close() => Enabled = false;
}
// end-snippet

// begin-snippet: inbound-status-root
// A message a tenant's Acme account sent, its status tracked with Acme until it settles: the latest Acme reported, by the number
// Acme gave each change, never the order the deliveries ran in. So an earlier status's delivery retried after a later one's is
// kept below it, and a carrier's failed, then delivered, ends delivered.
public sealed class SentMessage : IAggregateRoot
{
    private SentMessage(Guid id, Guid connection, string tenant, string acmeId, DateTimeOffset sentAt)
    {
        Id = id;
        Connection = connection;
        Tenant = tenant;
        AcmeId = acmeId;
        SentAt = sentAt;
        Status = "queued";
    }

    public Guid Id { get; private set; }

    public Guid Connection { get; private set; }

    public string Tenant { get; private set; }

    public string AcmeId { get; private set; }

    public DateTimeOffset SentAt { get; private set; }

    public string Status { get; private set; }

    public long StatusSequence { get; private set; }

    public bool Settled { get; private set; }

    public uint Version { get; private set; }

    public static SentMessage Sent(Guid id, Guid connection, string tenant, string acmeId, DateTimeOffset sentAt) => new(id, connection, tenant, acmeId, sentAt);

    public void Track(long sequence, string status)
    {
        if (sequence > StatusSequence)
        {
            StatusSequence = sequence;
            Status = status;
            Settled = status is "delivered" or "failed";
        }
    }
}
// end-snippet
