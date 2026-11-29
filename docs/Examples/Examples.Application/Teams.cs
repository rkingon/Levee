using Examples.Contracts;
using Examples.Domain;
using Levee;

namespace Examples.Application;

public interface ITeams : IRepository<Team>
{
    void Add(Team team);

    /// <summary>The team with every member it has.</summary>
    Task<Team?> FindAsync(TeamId id, CancellationToken ct);
}

public interface IBills : IRepository<Bill>
{
    Task<Bill> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Every bill due by now, issued or not: a run may find one its last run's job already issued.</summary>
    Task<List<Guid>> DueAsync(DateTimeOffset now, CancellationToken ct);
}

// begin-snippet: bills-run
internal sealed class IssueDueBillsHandler(IBills bills, IJobs jobs) : IOperationHandler<IssueDueBills, int>
{
    public async Task<Result<int>> HandleAsync(IssueDueBills operation, OperationContext context, CancellationToken ct)
    {
        var queued = 0;
        foreach (var id in await bills.DueAsync(context.Now, ct))
        {
            var enqueued = await jobs.EnqueueAsync(new IssueBill(operation.Tenant, id), new JobOptions(Unique: true), ct);
            if (!enqueued.IsSuccess)
            {
                return enqueued.Error;
            }
            queued += enqueued.Value.Duplicate ? 0 : 1;
        }
        return queued;
    }
}
// end-snippet

// begin-snippet: bills-issue
internal sealed class IssueBillHandler(IBills bills) : IOperationHandler<IssueBill, Unit>
{
    public async Task<Result<Unit>> HandleAsync(IssueBill operation, OperationContext context, CancellationToken ct)
    {
        var bill = await bills.FindAsync(operation.Id, ct);
        if (bill.IssuedAt is not null)
        {
            return Unit.Value;
        }
        bill.Issue(context.Now);
        return Unit.Value;
    }
}
// end-snippet
