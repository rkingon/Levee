using Levee;

namespace Examples.Domain;

/// <summary>A bill, issued once: what's persisted of it says whether it has been.</summary>
public sealed class Bill : IAggregateRoot
{
    private Bill(Guid id, string tenant, DateTimeOffset dueAt)
    {
        Id = id;
        Tenant = tenant;
        DueAt = dueAt;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public DateTimeOffset DueAt { get; private set; }

    public DateTimeOffset? IssuedAt { get; private set; }

    public static Bill Open(Guid id, string tenant, DateTimeOffset dueAt) => new(id, tenant, dueAt);

    public void Issue(DateTimeOffset now) => IssuedAt = now;
}
