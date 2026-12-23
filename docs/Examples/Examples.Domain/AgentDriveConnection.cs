using Levee;

namespace Examples.Domain;

// begin-snippet: agent-consent-root
// An agent's Acme Drive, held to the agent: the row, and its grant's tokens, are the agent's, never a sibling agent's. The
// agent has no browser, so an owner of the tenant consents for it; which account their consent reached is kept with that
// consent's generation, so a later one that reaches another account is told apart.
public sealed class AgentDriveConnection : IAggregateRoot
{
    private AgentDriveConnection(Guid id, string tenant, string agent)
    {
        Id = id;
        Tenant = tenant;
        Agent = agent;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Agent { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public string? Account { get; private set; }

    public string? Consent { get; private set; }

    public uint Version { get; private set; }

    public static AgentDriveConnection Start(Guid id, string tenant, string agent) => new(id, tenant, agent);

    public bool HeldBy(string? agent) => Agent == agent;

    /// <summary>Whether a consent that reached <paramref name="account"/> may stand: the account the agent's Drive reached before, or a first.</summary>
    public bool Reaches(string account) => Account is null || Account == account;

    public void Reached(string account, ConsentGeneration consent)
    {
        Account = account;
        Consent = consent.ToString();
    }
}
// end-snippet
