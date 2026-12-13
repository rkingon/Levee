using Examples.Contracts;
using Examples.Domain;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

// begin-snippet: team-port
public interface ITeams : IRepository<Team>
{
    void Add(Team team);

    /// <summary>The team with every member it has.</summary>
    Task<Team?> FindAsync(TeamId id, CancellationToken ct);
}
// end-snippet

// begin-snippet: versioned-edit-flush
internal sealed class RenameTeamHandler(ITeams teams, IFlush flush) : IOperationHandler<RenameTeam, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(RenameTeam operation, OperationContext context, CancellationToken ct)
    {
        if (await teams.FindAsync(new TeamId(operation.Id), ct) is not { } team)
        {
            return Error.NotFound("team.missing", "There's no such team.");
        }
        team.Rename(operation.Name);
        // The version is the database's, written by the save: flushed first, the answer carries the one this edit made, which
        // the caller's next edit is held to. Unflushed, it would carry the version the edit started from.
        await flush.FlushAsync(ct);
        return new TeamView(team.Id.Value, team.Name, team.Version);
    }
}
// end-snippet

// begin-snippet: read-versioned-handler
internal sealed class PublishRosterHandler(ITeams teams, INotes notes) : IOperationHandler<PublishRoster, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishRoster operation, OperationContext context, CancellationToken ct)
    {
        // Loaded at another version than the one named, the call is refused here; moved after, it's refused as it commits.
        if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team)
        {
            return Error.NotFound("team.missing", "There's no such team.");
        }
        var roster = $"{team.Name}: {team.Members.Count} members, {team.Members.Count(m => m.Lead)} leading";
        await notes.AddAsync(Note.Create(operation.Note, operation.Tenant, roster, context.Now), ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: aggregate-history
internal sealed class TeamHistoryHandler(IAggregateHistory history) : IOperationHandler<TeamHistory, IReadOnlyList<TeamChange>>
{
    public async Task<Result<IReadOnlyList<TeamChange>>> HandleAsync(TeamHistory operation, OperationContext context, CancellationToken ct)
    {
        // The audit every write records, read in this operation's transaction: another tenant's team has no history here.
        var changes = await history.OfAsync(new TeamId(operation.Team), ct);
        return Result<IReadOnlyList<TeamChange>>.Success([.. changes.Select(c => new TeamChange(c.At, c.Subject, c.Operation))]);
    }
}
// end-snippet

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
