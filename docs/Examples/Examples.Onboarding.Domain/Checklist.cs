using Levee;

namespace Examples.Onboarding.Domain;

/// <summary>A tenant's onboarding: the module's own aggregate, in the app's database.</summary>
public sealed class Checklist : IAggregateRoot
{
    private Checklist(Guid id, string tenant, string title)
    {
        Id = id;
        Tenant = tenant;
        Title = title;
    }

    public Guid Id { get; private set; }
    public string Tenant { get; private set; }
    public string Title { get; private set; }
    public bool Done { get; private set; }

    public static Checklist Start(Guid id, string tenant, string title) => new(id, tenant, title);

    public void Complete() => Done = true;
}
