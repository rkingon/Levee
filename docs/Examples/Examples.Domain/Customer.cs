using Levee;

namespace Examples.Domain;

/// <summary>A tenant's customer: found by a search of their name, their company, their email or their phone.</summary>
public sealed class Customer : IAggregateRoot
{
    private Customer(Guid id, string tenant, string name, string? company, string? email, string? phone)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
        Company = company;
        Email = email;
        Phone = phone;
    }

    public Guid Id { get; private set; }
    public string Tenant { get; private set; }
    public string Name { get; private set; }
    public string? Company { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public bool Archived { get; private set; }

    public static Customer Add(Guid id, string tenant, string name, string? company, string? email, string? phone) => new(id, tenant, name, company, email, phone);

    public void Archive() => Archived = true;
}
