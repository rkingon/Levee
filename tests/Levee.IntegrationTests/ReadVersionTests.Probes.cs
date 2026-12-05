using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>Where a roster's call is, by its note's id: whether its handler got past its load, and the gates it waits at.</summary>
internal static class Rosters
{
    public static readonly ConcurrentDictionary<Guid, bool> Acted = new();

    private static readonly ConcurrentDictionary<(Guid, string), TaskCompletionSource> Gates = new();

    private static TaskCompletionSource Gate(Guid note, string what) =>
        Gates.GetOrAdd((note, what), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    /// <summary>Its handler has read the team.</summary>
    public static TaskCompletionSource Read(Guid note) => Gate(note, "read");

    /// <summary>What it waits for, once it has, before it returns.</summary>
    public static TaskCompletionSource Go(Guid note) => Gate(note, "go");
}

public enum RosterAct
{
    Publish,

    /// <summary>Reads the team, then waits for the test before it writes and commits.</summary>
    WaitAfterRead,

    /// <summary>Writes without loading the team: only the commit holds it.</summary>
    Blind,
}

/// <summary>A note of a team's roster, written held to the version of the team it was derived from.</summary>
[Operation("probe.team_roster", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["team.missing"])]
public sealed record PublishRoster(string Tenant, Guid Team, uint Version, Guid Note, RosterAct Act = RosterAct.Publish)
    : IOperation<Unit>, IScopedOperation, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Team);

    uint IReadVersionedOperation<TeamId>.ReadVersion => Version;
}

internal sealed class PublishRosterHandler(ITeams teams, INotes notes) : IOperationHandler<PublishRoster, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishRoster operation, OperationContext context, CancellationToken ct)
    {
        var roster = "unread";
        if (operation.Act != RosterAct.Blind)
        {
            if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team)
            {
                return Error.NotFound("team.missing", "There's no such team.");
            }
            Rosters.Acted[operation.Note] = true;
            roster = $"{team.Name}: {team.Members.Count}";
            if (operation.Act == RosterAct.WaitAfterRead)
            {
                Rosters.Read(operation.Note).SetResult();
                await Rosters.Go(operation.Note).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
        }
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From(roster).Value, context.Now));
        return Unit.Value;
    }
}

/// <summary>Renames one team after another it read: held to the version of each, the first as an edit, the second as a read.</summary>
[Operation("probe.team_rename_reading", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["team.missing"])]
public sealed record RenameReading(string Tenant, Guid Team, uint Version, Guid Read, uint ReadAt, string Name, bool Meet = false)
    : IOperation<Unit>, IScopedOperation, IVersionedOperation<TeamId>, IReadVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Team);

    TeamId IReadVersionedOperation<TeamId>.ReadRootId => new(Read);

    uint IReadVersionedOperation<TeamId>.ReadVersion => ReadAt;
}

internal sealed class RenameReadingHandler(ITeams teams, IFlush flush) : IOperationHandler<RenameReading, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RenameReading operation, OperationContext context, CancellationToken ct)
    {
        if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team || await teams.FindAsync(new TeamId(operation.Read), ct) is not { } read)
        {
            return Error.NotFound("team.missing", "There's no such team.");
        }
        team.Rename($"{operation.Name} after {read.Name}");
        if (operation.Meet)
        {
            // Each holds the team it edits, then both commit, each taking the other's for share.
            await flush.FlushAsync(ct);
            await Overlap.MeetAsync(operation.Team.CompareTo(operation.Read) < 0 ? operation.Team : operation.Read, ct);
        }
        return Unit.Value;
    }
}

/// <summary>Queues a roster as a job, held to the version its caller read.</summary>
[Operation("probe.queue_roster", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record QueueRoster(string Tenant, Guid Team, uint Version, Guid Note) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class QueueRosterHandler(IJobs jobs) : IOperationHandler<QueueRoster, long>
{
    public async Task<Result<long>> HandleAsync(QueueRoster operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new PublishRoster(operation.Tenant, operation.Team, operation.Version, operation.Note),
            new JobOptions(Queue: "rosters"), ct);
        return queued.IsSuccess ? queued.Value.JobId : queued.Error;
    }
}

/// <summary>
/// An interceptor of the test's: an armed roster's call waits as its audit is written, after its commit took the team for
/// share and before it commits.
/// </summary>
internal sealed class PausesBeforeTheAudit : DbCommandInterceptor
{
    private static readonly ConcurrentDictionary<Guid, (TaskCompletionSource Reached, TaskCompletionSource Go)> Armed = new();

    public static (TaskCompletionSource Reached, TaskCompletionSource Go) Arm(Guid note) => Armed.GetOrAdd(note, _ =>
        (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("levee_audit_write", StringComparison.Ordinal))
        {
            foreach (var (note, (reached, go)) in Armed)
            {
                if (command.Parameters.Cast<DbParameter>().Any(p => p.Value is string text && text.Contains(note.ToString(), StringComparison.Ordinal)))
                {
                    reached.TrySetResult();
                    await go.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                }
            }
        }
        return result;
    }
}
