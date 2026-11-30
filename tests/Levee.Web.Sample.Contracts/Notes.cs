using Levee;

namespace WebSample.Contracts;

public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt, bool Pinned = false);

[Operation("notes.list", "member", Summary = "The tenant's notes, oldest first.")]
public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.archive", "member", Summary = "Takes a note off the tenant's list.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ArchiveNote(string Tenant, Guid Id) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.pin", "member", Summary = "Pins a note to the tenant's list, or unpins it.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PinNote(string Tenant, Guid Id, bool Pinned) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.watch", "member", Summary = "A tenant's notes, then each one as it changes.")]
public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
