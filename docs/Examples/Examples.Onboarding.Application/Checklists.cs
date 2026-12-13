using Examples.Onboarding.Contracts;
using Examples.Onboarding.Domain;
using Levee;

namespace Examples.Onboarding.Application;

public interface IChecklists : IRepository<Checklist>
{
    void Add(Checklist checklist);

    Task<Checklist?> FindAsync(Guid id, CancellationToken ct);
}

internal sealed class StartChecklistHandler(IChecklists checklists) : IOperationHandler<StartChecklist, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartChecklist operation, OperationContext context, CancellationToken ct)
    {
        if (await checklists.FindAsync(operation.Id, ct) is null)
        {
            checklists.Add(Checklist.Start(operation.Id, operation.Tenant, operation.Title));
        }
        return Unit.Value;
    }
}

internal sealed class ChecklistOfHandler(IChecklists checklists) : IOperationHandler<ChecklistOf, ChecklistView>
{
    // By its id alone: which tenant's rows the read sees is the database's to hold, not this query's.
    public async Task<Result<ChecklistView>> HandleAsync(ChecklistOf operation, OperationContext context, CancellationToken ct) =>
        await checklists.FindAsync(operation.Id, ct) is { } checklist
            ? new ChecklistView(checklist.Id, checklist.Title, checklist.Done)
            : Error.NotFound("checklist.missing", "There's no such checklist.");
}
