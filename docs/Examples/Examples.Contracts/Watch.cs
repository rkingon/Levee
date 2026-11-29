using Levee;

namespace Examples.Contracts;

[Operation("notes.list", "member", Summary = "A tenant's notes.")]
public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.get", "member", Summary = "One note.", Errors = ["notes.not_found"])]
public sealed record GetNote(Guid Id, string Tenant) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: subscription-contract
[Operation("notes.watch", "member", Summary = "A tenant's notes, then each one as it changes.")]
public sealed record WatchNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
