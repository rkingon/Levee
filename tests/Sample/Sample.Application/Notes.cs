using Levee;
using Sample.Contracts;
using Sample.Domain;

namespace Sample.Application;

/// <summary>
/// Words this app's operations refuse in a note's text: a moderation policy of the app's, which list a setting picks, not an
/// invariant of the note. The port doesn't know where the words come from.
/// </summary>
[Port(SelectedBy = "Sample:BannedWords")]
public interface IBannedWords
{
    bool Contains(string text);
}

/// <summary>
/// A note's text in another language. Who translates is a deployment's choice, and one that offers none needn't say so; the
/// port doesn't know whether a vendor answers, or how.
/// </summary>
[Port(SelectedBy = "Sample:Translations", Default = "none")]
public interface ITranslations
{
    Task<Result<NoteText>> TranslateAsync(NoteText text, Language language, CancellationToken ct);
}

public interface INotes : IRepository<Note>
{
    void Add(Note note);

    Task<Note?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>The unit of work's scope decides whose notes these are.</summary>
    Task<IReadOnlyList<Note>> ListAsync(CancellationToken ct);
}

internal sealed class CreateNoteHandler(INotes notes, IBannedWords banned, IFlush flush) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct)
    {
        var text = NoteTexts.Allowed(operation.Text, banned);
        if (!text.IsSuccess)
        {
            return text.Error;
        }
        var note = Note.Create(operation.Id, operation.Tenant, text.Value, context.Now);
        notes.Add(note);
        // Tracked before the write is flushed: one that fails to commit sends nothing.
        context.Track(new NoteWritten(note.Id, note.Text.Value, note.Text.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length));
        // Written inside the operation, so the view carries the version just written.
        await flush.FlushAsync(ct);
        return View(note);
    }

    internal static NoteView View(Note note) => new(note.Id, note.Text.Value, note.CreatedAt, note.Version);
}

internal sealed class EditNoteHandler(INotes notes, IBannedWords banned, IFlush flush) : IOperationHandler<EditNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(EditNote operation, OperationContext context, CancellationToken ct)
    {
        var text = NoteTexts.Allowed(operation.Text, banned);
        if (!text.IsSuccess)
        {
            return text.Error;
        }
        if (await notes.FindAsync(operation.Id, ct) is not { } note)
        {
            return Error.NotFound("note.missing", "There's no such note.");
        }
        note.Edit(text.Value);
        // Written inside the operation, so the view carries the version just written.
        await flush.FlushAsync(ct);
        return CreateNoteHandler.View(note);
    }
}

/// <summary>How many notes a list shows at most, set per deployment: the handler takes the record, never the configuration.</summary>
[Settings("Sample:Notes")]
internal sealed record NoteSettings(int Listed = 500);

internal sealed class ListNotesHandler(INotes notes, NoteSettings settings) : IOperationHandler<ListNotes, IReadOnlyList<NoteView>>
{
    public async Task<Result<IReadOnlyList<NoteView>>> HandleAsync(ListNotes operation, OperationContext context, CancellationToken ct) =>
        (await notes.ListAsync(ct)).Take(settings.Listed).Select(CreateNoteHandler.View).ToList();
}

internal sealed class NoteHistoryHandler(IAggregateHistory history) : IOperationHandler<NoteHistory, IReadOnlyList<NoteChangeView>>
{
    public async Task<Result<IReadOnlyList<NoteChangeView>>> HandleAsync(NoteHistory operation, OperationContext context, CancellationToken ct) =>
        (await history.OfAsync(operation.Id, ct)).Select(c => new NoteChangeView(c.At, c.Subject, c.Operation)).ToList();
}

/// <summary>
/// A text as Lingo translated it into a language, which Lingo bills for each time it's asked: kept a day, in the tenant's own
/// scope, so another tenant with the same text asks Lingo itself.
/// </summary>
[CacheKey(ExpirySeconds = 86_400)]
internal sealed record TranslationOf(string Text, string Language) : ICacheKey<string>;

internal sealed class TranslateNoteHandler(INotes notes, ITranslations translations, ICache cache) : IOperationHandler<TranslateNote, TranslationView>
{
    public async Task<Result<TranslationView>> HandleAsync(TranslateNote operation, OperationContext context, CancellationToken ct)
    {
        var language = Language.From(operation.Language);
        if (!language.IsSuccess)
        {
            return language.Error;
        }
        if (await notes.FindAsync(operation.Id, ct) is not { } note)
        {
            return Error.NotFound("note.missing", "There's no such note.");
        }
        var translated = await cache.GetOrCreateAsync(new TranslationOf(note.Text.Value, language.Value.Code),
            async c => (await translations.TranslateAsync(note.Text, language.Value, c)).Map(text => text.Value), ct);
        return translated.Map(text => new TranslationView(note.Id, language.Value.Code, text));
    }
}

internal sealed class CreateNoteLaterHandler(IJobs jobs) : IOperationHandler<CreateNoteLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CreateNoteLater operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new CreateNote(context.NewId(), operation.Tenant, operation.Text), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>The text an operation sets on a note: the domain's own rule for it, then this app's policy on words.</summary>
internal static class NoteTexts
{
    public static Result<NoteText> Allowed(string text, IBannedWords banned)
    {
        var held = NoteText.From(text);
        return held.IsSuccess && banned.Contains(held.Value.Value) ? Error.Validation("note.banned", "That note holds a banned word.") : held;
    }
}
