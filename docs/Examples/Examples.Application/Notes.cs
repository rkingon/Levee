using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface INotes : IRepository<Note>
{
    Task AddAsync(Note note, CancellationToken ct);
}

[Port]
public interface INoteCounts
{
    Task<int> CountAsync(CancellationToken ct);
}

[Port]
public interface ITenants
{
    Task<IReadOnlyList<TenantView>> ListAsync(CancellationToken ct);
}

// begin-snippet: operation-handler
internal sealed class CreateNoteHandler(INotes notes) : IOperationHandler<CreateNote, NoteView>
{
    public async Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Text.Length > Note.MaxLength)
        {
            return Error.Validation("notes.too_long", $"A note holds at most {Note.MaxLength} characters.");
        }
        var note = Note.Create(operation.Id, operation.Tenant, operation.Text, context.Now);
        await notes.AddAsync(note, ct);
        return new NoteView(note.Id, note.Text, note.CreatedAt);
    }
}
// end-snippet

internal sealed class ListTenantsHandler(ITenants tenants) : IOperationHandler<ListTenants, IReadOnlyList<TenantView>>
{
    public async Task<Result<IReadOnlyList<TenantView>>> HandleAsync(ListTenants operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TenantView>>.Success(await tenants.ListAsync(ct));
}

// begin-snippet: event-track
internal sealed class ImportNotesHandler(INotes notes) : IOperationHandler<ImportNotes, int>
{
    public async Task<Result<int>> HandleAsync(ImportNotes operation, OperationContext context, CancellationToken ct)
    {
        foreach (var line in operation.Lines)
        {
            await notes.AddAsync(Note.Create(context.NewId(), operation.Tenant, line, context.Now), ct);
        }
        // Commits with the write's audit record, so a rollback sends nothing.
        context.Track(new NotesImported(operation.Lines.Count, operation.ImportedFrom));
        return operation.Lines.Count;
    }
}
// end-snippet

internal sealed class CountNotesHandler(INoteCounts counts) : IOperationHandler<CountNotes, int>
{
    public async Task<Result<int>> HandleAsync(CountNotes operation, OperationContext context, CancellationToken ct) => await counts.CountAsync(ct);
}

internal sealed class GetPlayerHandler : IOperationHandler<GetPlayer, PlayerView>
{
    public Task<Result<PlayerView>> HandleAsync(GetPlayer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<PlayerView>>(new PlayerView(operation.Id, "Ada"));
}
