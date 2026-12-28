using Examples.Application;
using Microsoft.EntityFrameworkCore;

namespace Examples.Adapters;

// The organization's keywords are under EnableScopeParentIsolation, so a read at its level sees its own alone.
internal sealed class EfKeywordRoutes(AppDbContext db) : IKeywordRoutes
{
    public Task<string?> ProjectForAsync(string line, string keyword, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"select project as \"Value\" from keyword_routes where line = {line} and keyword = {keyword}").SingleOrDefaultAsync(ct);
}

// The organization's numbers are under EnableScopeParentIsolation too: one indexed read sees its own alone.
internal sealed class EfNumbers(AppDbContext db) : INumbers
{
    public Task<bool> HoldsAsync(string number, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"select exists (select 1 from organization_numbers where number = {number}) as \"Value\"").SingleAsync(ct);
}

// A project's texts are under EnableScopePartitionIsolation, so the write lands in the project the route chose, or nowhere.
internal sealed class EfInbox(AppDbContext db) : IInbox
{
    public Task AddAsync(Guid id, string project, string connection, string eventId, string line, string phone, string body, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into inbound_texts (id, project, connection, event_id, line, phone, body)
            values ({id}, {project}, {connection}, {eventId}, {line}, {phone}, {body})
            """, ct);
}
