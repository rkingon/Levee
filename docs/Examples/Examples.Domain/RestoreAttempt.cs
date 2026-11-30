using Levee;

namespace Examples.Domain;

/// <summary>A restore of a tenant's notes that was tried, kept whether or not the restore itself committed.</summary>
public sealed class RestoreAttempt : IAggregateRoot
{
    private RestoreAttempt(Guid id, string tenant, string export, int lines, string triedBy, DateTimeOffset at)
    {
        Id = id;
        Tenant = tenant;
        Export = export;
        Lines = lines;
        TriedBy = triedBy;
        At = at;
    }

    public Guid Id { get; private set; }
    public string Tenant { get; private set; }
    public string Export { get; private set; }
    public int Lines { get; private set; }

    /// <summary>The subject of whoever tried it: the record runs as the system, so who it's about is its data.</summary>
    public string TriedBy { get; private set; }
    public DateTimeOffset At { get; private set; }

    public static RestoreAttempt Record(Guid id, string tenant, string export, int lines, string triedBy, DateTimeOffset at) =>
        new(id, tenant, export, lines, triedBy, at);
}
