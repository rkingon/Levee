using Levee;

namespace Examples.Contracts;

public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt);

public sealed record TenantView(string Key, string Name);

// begin-snippet: operation-contract
[Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["notes.too_long"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("tenants.list", "platform-admin", Summary = "Every tenant.", Platform = true)]
public sealed record ListTenants : IOperation<IReadOnlyList<TenantView>>;
// end-snippet

[Operation("players.get", "anyone", Summary = "A player.", Unscoped = true)]
public sealed record GetPlayer(Guid Id) : IOperation<PlayerView>;

// begin-snippet: retired-name
// Was PlayerView(Guid Id, string Name, int Score = 0)
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name);
// end-snippet
