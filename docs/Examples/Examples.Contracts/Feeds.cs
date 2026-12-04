using Levee;

namespace Examples.Contracts;

// begin-snippet: feed-contract
// A sync: the client keeps Next and sends it back as After, FeedCursor.Start ("") the first time.
[Operation("notes.since", "member", Summary = "The tenant's notes past a cursor, a page at a time.")]
public sealed record NotesSince(string Tenant, FeedCursor After) : IOperation<NotesPage>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record NotesPage(IReadOnlyList<NoteView> Notes, FeedCursor Next);
// end-snippet
