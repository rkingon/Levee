using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface INotes : IRepository<Note>
{
    Task AddAsync(Note note, CancellationToken ct);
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

internal sealed class GetPlayerHandler : IOperationHandler<GetPlayer, PlayerView>
{
    public Task<Result<PlayerView>> HandleAsync(GetPlayer operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<PlayerView>>(new PlayerView(operation.Id, "Ada"));
}
