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

// begin-snippet: event-declared
// A fact the operation itself doesn't say: a record in Contracts, its members in the contract language, marked as an input's are.
[ProductEvent("Notes Imported")]
public sealed record NotesImported(int Count, [property: Personal] string ImportedFrom);
// end-snippet

[Operation("notes.import", "member", Summary = "Writes a note per line of what's imported.", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record ImportNotes(string Tenant, string ImportedFrom, IReadOnlyList<string> Lines) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: event-ignored
// Polled while a screen stays open: no product event, observed or committed.
[ProductEvent(Ignore = true)]
[Operation("notes.count", "member", Summary = "How many notes the tenant has.")]
public sealed record CountNotes(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("players.get", "anyone", Summary = "A player.", Unscoped = true)]
public sealed record GetPlayer(Guid Id) : IOperation<PlayerView>;

// begin-snippet: retired-name
// Was PlayerView(Guid Id, string Name, int Score = 0)
[Retired("score")]
public sealed record PlayerView(Guid Id, string Name);
// end-snippet
