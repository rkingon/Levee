using Levee;

namespace Examples.Contracts;

// begin-snippet: feed-contract
// A sync: the client keeps Next and sends it back as After, FeedCursor.Start ("") the first time.
[Operation("notes.since", "member", Summary = "The tenant's notes past a cursor, a page at a time.")]
public sealed record NotesSince(string Tenant, FeedCursor After) : IOperation<NotesPage>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Pending: rows are committed past Next but held back behind an older transaction still running, so ask again soon.
public sealed record NotesPage(IReadOnlyList<NoteView> Notes, FeedCursor Next, bool Pending);
// end-snippet

// begin-snippet: feed-now-contract
// A live view that wants only what comes next: it starts at the cursor this answers, past every note committed now.
[Operation("notes.now", "member", Summary = "The cursor past the tenant's notes committed now.")]
public sealed record NotesNow(string Tenant) : IOperation<FeedCursor>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: resumable-contract
// A tenant's notes as they're posted, resumed where its reader was: the notes feed is where it resumes from.
[Operation("notes.follow", "member", Summary = "A tenant's notes, then each one as it's posted, resumed where its reader was.")]
public sealed record FollowNotes(string Tenant) : ISubscription<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
