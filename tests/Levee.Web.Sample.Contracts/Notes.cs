using Levee;

namespace WebSample.Contracts;

public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt);

[Operation("notes.list", "member", Summary = "The tenant's notes, oldest first.")]
public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.watch", "member", Summary = "A tenant's notes, then each one as it changes.")]
public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
