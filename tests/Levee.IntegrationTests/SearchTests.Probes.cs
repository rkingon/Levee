using Levee.EntityFrameworkCore;

namespace Levee.IntegrationTests;

public sealed record ContactHits(IReadOnlyList<string> Names, bool Truncated);

/// <summary>A tenant's contacts a text finds, through the dispatcher.</summary>
[Operation("probe.search_contacts", "member")]
public sealed record SearchContacts(string Tenant, string Text) : IOperation<ContactHits>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>The same, kept.</summary>
[Operation("probe.kept_search_contacts", "member")]
[Cached(Seconds = 60)]
public sealed record KeptSearchContacts(string Tenant, string Text) : IOperation<ContactHits>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Port]
internal interface IContactSearch
{
    Task<SearchPage<string>> SearchAsync(string text, CancellationToken ct);
}

[Adapter]
internal sealed class EfContactSearch(ContactsDb db) : IContactSearch
{
    public async Task<SearchPage<string>> SearchAsync(string text, CancellationToken ct)
    {
        var page = await db.Set<Contact>().Where(c => c.Active).SearchAsync(text, 20, ct);
        return new SearchPage<string>([.. page.Rows.Select(c => c.Name)], page.Truncated);
    }
}

internal sealed class SearchContactsHandler(IContactSearch search) : IOperationHandler<SearchContacts, ContactHits>
{
    public async Task<Result<ContactHits>> HandleAsync(SearchContacts operation, OperationContext context, CancellationToken ct)
    {
        var page = await search.SearchAsync(operation.Text, ct);
        return new ContactHits(page.Rows, page.Truncated);
    }
}

internal sealed class KeptSearchContactsHandler(IContactSearch search) : IOperationHandler<KeptSearchContacts, ContactHits>
{
    public async Task<Result<ContactHits>> HandleAsync(KeptSearchContacts operation, OperationContext context, CancellationToken ct)
    {
        var page = await search.SearchAsync(operation.Text, ct);
        return new ContactHits(page.Rows, page.Truncated);
    }
}
