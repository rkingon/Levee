using Levee;

namespace Sample.Contracts;

/// <summary>A note's title went when a note became its text alone; an answer kept with it may still be read, so its name stays retired.</summary>
[Retired("title")]
public sealed record NoteView(Guid Id, string Text, DateTimeOffset CreatedAt, uint Version);

/// <summary>The caller picks the id, so a repeat (a retried request, a job run twice) conflicts instead of writing a second note.</summary>
[Brief("A note a member keeps", Shape = "Send CreateNote(id, tenant, text) as the member, its id picked once per note, so a retry conflicts.",
    Index = "`CreateNote` sent as the member", Doc = "docs/notes.md#Keeping a note")]
[Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["note.empty", "note.banned"])]
public sealed record CreateNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.list", "member", Summary = "The tenant's notes, oldest first.")]
public sealed record ListNotes(string Tenant) : IOperation<IReadOnlyList<NoteView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's dashboard asks on every open: kept until a write in the tenant commits, the same for whoever asks.</summary>
[Brief("A costly read asked again (a dashboard, a price list, a report)", Shape = "Send CountNotes(tenant) as the member: kept five minutes at most, until a write in the tenant commits; never counted again by a handler of your own.",
    Index = "`CountNotes` sent as the member", Doc = "Sample.Contracts/Notes.cs")]
[Operation("notes.count", "member", Summary = "How many notes the tenant has.")]
[Cached(Seconds = 300, Shared = true)]
public sealed record CountNotes(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("notes.create_later", "member", Summary = "Writes a note in a job.", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record CreateNoteLater(string Tenant, string Text) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Held to the version its caller saw: an edit made on a note someone else has changed since is refused, not lost.</summary>
[ProductEvent("Note Edited")]
[Operation("notes.edit", "member", Summary = "Rewrites a note.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["note.empty", "note.banned", "note.missing"])]
public sealed record EditNote(Guid Id, string Tenant, string Text, uint Version) : IOperation<NoteView>, IScopedOperation, IVersionedOperation<Guid>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    Guid IVersionedOperation<Guid>.RootId => Id;
}

/// <summary>What a note's writer wrote, as product analytics counts it: its text is the writer's own words, so it's personal.</summary>
[ProductEvent("Note Written")]
public sealed record NoteWritten(Guid Note, [property: Personal] string Text, int Words);

public sealed record NoteChangeView(DateTimeOffset At, string Subject, string Operation);

/// <summary>A history read, polled as a screen stays open: no product event of its own.</summary>
[ProductEvent(Ignore = true)]
[Operation("notes.history", "member", Summary = "Who changed a note, and when, oldest first.")]
public sealed record NoteHistory(Guid Id, string Tenant) : IOperation<IReadOnlyList<NoteChangeView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record TranslationView(Guid Note, string Language, string Text);

/// <summary>A note read in another language, by whatever translates for this deployment, if anything does.</summary>
[Operation("notes.translate", "member", Summary = "A note's text in another language.",
    Errors = ["note.missing", "language.invalid", "translation.unsupported", "translation.off"])]
public sealed record TranslateNote(Guid Id, string Tenant, string Language) : IOperation<TranslationView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
