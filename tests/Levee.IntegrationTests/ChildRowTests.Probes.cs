using System.Reflection;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Levee.Cases;
using Npgsql;
using Sample.Adapters;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>An interceptor of the app's own: it promotes every member of an armed team it finds as a save begins.</summary>
internal sealed class PromotesAsItSaves : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var member in eventData.Context!.ChangeTracker.Entries<Sample.Domain.Member>().Where(m => Armed.ContainsKey(m.Entity.TeamId)))
        {
            member.Property(m => m.Lead).CurrentValue = true;
        }
        return ValueTask.FromResult(result);
    }
}

/// <summary>Two operations taking turns over one member: one has read it, the other has committed.</summary>
internal static class Interleave
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), TaskCompletionSource> Gates = new();

    private static TaskCompletionSource Gate(Guid member, string what) =>
        Gates.GetOrAdd((member, what), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    public static TaskCompletionSource Read(Guid member) => Gate(member, "read");

    public static TaskCompletionSource Committed(Guid member) => Gate(member, "committed");
}

/// <summary>An interceptor of the app's own, before Levee's: it suppresses a save of an armed team.</summary>
internal sealed class SuppressesWhenArmed : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(eventData.Context!.ChangeTracker.Entries<Team>().Any(t => Armed.ContainsKey(t.Entity.Id)) ? InterceptionResult<int>.SuppressWithResult(0) : result);
}

/// <summary>An interceptor of the app's own, before Levee's: once a save of an armed team is written, it demotes its members on the objects.</summary>
internal sealed class DemotesAfterSaving : SaveChangesInterceptor
{
    public static System.Collections.Concurrent.ConcurrentDictionary<TeamId, bool> Armed { get; } = new();

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        // On the object itself, as the app's code would: the tracker hears nothing until it next looks.
        foreach (var member in eventData.Context!.ChangeTracker.Entries<Sample.Domain.Member>().Where(m => Armed.ContainsKey(m.Entity.TeamId)).ToList())
        {
            typeof(Sample.Domain.Member).GetProperty(nameof(Sample.Domain.Member.Lead))!.SetValue(member.Entity, false);
        }
        return ValueTask.FromResult(result);
    }
}

/// <summary>What a test does to a team, by name: each a way the unit of work holds a team's members to its version, or refuses.</summary>
[Operation("probe.team", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record TeamProbe(string Tenant, Guid Team, string Act, Guid? Member, Guid? Other, Guid? OtherMember = null) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TeamProbeHandler(ITeamProbe teams, IFlush flush, IAggregateHistory history) : IOperationHandler<TeamProbe, string>
{
    public async Task<Result<string>> HandleAsync(TeamProbe operation, OperationContext context, CancellationToken ct)
    {
        var id = new TeamId(operation.Team);
        switch (operation.Act)
        {
            case "promote-held":
            {
                var team = await teams.FindAsync(id, ct);
                await Overlap.MeetAsync(operation.Team, ct);
                team.Promote(operation.Member!.Value);
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                await flush.FlushAsync(ct);
                break;
            }
            case "promote-both":
            {
                var mine = await teams.FindAsync(id, ct);
                var theirs = await teams.FindAsync(new TeamId(operation.Other!.Value), ct);
                // Both calls meet under one key, whichever team each loaded first.
                await Overlap.MeetAsync(operation.Team.CompareTo(operation.Other.Value) < 0 ? operation.Team : operation.Other.Value, ct);
                mine.Promote(operation.Member!.Value);
                theirs.Promote(operation.OtherMember!.Value);
                break;
            }
            case "rename":
                (await teams.FindAsync(id, ct)).Rename("renamed");
                break;
            case "step-down":
                if ((await teams.FindAsync(id, ct)).StepDown(operation.Member!.Value) is { IsSuccess: false } refused)
                {
                    return refused.Error;
                }
                break;
            case "load":
                await teams.FindAsync(id, ct);
                break;
            case "promote":
                (await teams.FindAsync(id, ct)).Promote(operation.Member!.Value);
                await flush.FlushAsync(ct);
                break;
            case "flush-each":
            {
                var mine = await teams.FindAsync(id, ct);
                var theirs = await teams.FindAsync(new TeamId(operation.Other!.Value), ct);
                mine.Promote(operation.Member!.Value);
                await flush.FlushAsync(ct);
                await Overlap.MeetAsync(operation.Team.CompareTo(operation.Other.Value) < 0 ? operation.Team : operation.Other.Value, ct);
                theirs.Promote(operation.OtherMember!.Value);
                await flush.FlushAsync(ct);
                break;
            }
            case "rename-and-add":
            {
                var team = await teams.FindAsync(id, ct);
                team.Rename("renamed");
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                break;
            }
            case "add":
                (await teams.FindAsync(id, ct)).Add(operation.Other!.Value, $"{operation.Other}@example.com");
                break;
            case "add-twice":
            {
                var team = await teams.FindAsync(id, ct);
                team.Add(operation.Other!.Value, $"{operation.Other}@example.com");
                await flush.FlushAsync(ct);
                team.Add(context.NewId(), $"{context.NewId()}@example.com");
                await flush.FlushAsync(ct);
                break;
            }
            case "history":
                return string.Join(",", (await history.OfAsync(id, ct)).Select(c => c.Operation));
            default:
                await teams.ActAsync(operation.Act, id, operation.Member, operation.Other, ct);
                break;
        }
        return "done";
    }
}

/// <summary>Held to the team's version its caller saw, promotes a member; and, when told, adds one to another team too.</summary>
[Operation("probe.team_promote_versioned", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PromoteVersioned(string Tenant, Guid Team, Guid Member, uint Version, Guid? AlsoAddTo = null)
    : IOperation<Unit>, IScopedOperation, IVersionedOperation<TeamId>
{
    string IScopedOperation.ScopeKey => Tenant;

    uint IVersionedOperation.ExpectedVersion => Version;

    TeamId IVersionedOperation<TeamId>.RootId => new(Team);
}

internal sealed class PromoteVersionedHandler(ITeamProbe teams) : IOperationHandler<PromoteVersioned, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PromoteVersioned operation, OperationContext context, CancellationToken ct)
    {
        (await teams.FindAsync(new TeamId(operation.Team), ct)).Promote(operation.Member);
        if (operation.AlsoAddTo is { } other)
        {
            (await teams.FindAsync(new TeamId(other), ct)).Add(context.NewId(), "also@example.com");
        }
        return Unit.Value;
    }
}

public interface ITeamProbe : IRepository<Team>
{
    Task<Team> FindAsync(TeamId id, CancellationToken ct);

    /// <summary>Reaches the team's members past the team, as a test needs to.</summary>
    Task ActAsync(string act, TeamId team, Guid? member, Guid? other, CancellationToken ct);
}

[Adapter]
internal sealed class EfTeamProbe(SampleDbContext db) : ITeamProbe
{
    public Task<Team> FindAsync(TeamId id, CancellationToken ct) => db.Set<Team>().SingleAsync(t => t.Id == id, ct);

    private static List<Sample.Domain.Member> MembersOf(Team team) =>
        (List<Sample.Domain.Member>)typeof(Team).GetField("_members", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(team)!;

    public async Task ActAsync(string act, TeamId team, Guid? member, Guid? other, CancellationToken ct)
    {
        switch (act)
        {
            case "add-apart":
                // A team made here, never loaded: only its new member is tracked.
                db.Add(Team.Form(team, (await db.Set<Team>().AsNoTracking().SingleAsync(t => t.Id == team, ct)).Tenant, "crew").Add(other!.Value, "apart@example.com").Value);
                break;
            case "change-apart":
                db.Entry(await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct)).Property(m => m.Lead).CurrentValue = true;
                break;
            case "filtered":
                (await db.Set<Team>().Include(t => t.Members.Where(m => m.Id != member)).SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "x@example.com");
                break;
            case "taken":
                (await db.Set<Team>().Include(t => t.Members.OrderBy(m => m.Id).Take(1)).SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "x@example.com");
                break;
            case "loaded-in-part":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                await db.Entry(found).Collection(t => t.Members).Query().Where(m => m.Id != member).LoadAsync(ct);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "attached":
            {
                // The team without its members, and one member read apart and attached to be changed.
                await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                var apart = await db.Set<Sample.Domain.Member>().AsNoTracking().SingleAsync(m => m.Id == member, ct);
                db.Update(apart);
                break;
            }
            case "attached-all":
            {
                // Every member there, but read apart and attached: what they say they were isn't the store's.
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                foreach (var apart in await db.Set<Sample.Domain.Member>().AsNoTracking().Where(m => m.TeamId == team).ToListAsync(ct))
                {
                    db.Attach(apart);
                    MembersOf(found).Add(apart);
                }
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "cleared":
            {
                // Loaded whole, the tracker cleared, and the same instances attached again.
                var found = await FindAsync(team, ct);
                db.ChangeTracker.Clear();
                db.Attach(found);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "state-by-hand":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                foreach (var apart in await db.Set<Sample.Domain.Member>().AsNoTracking().Where(m => m.TeamId == team).ToListAsync(ct))
                {
                    db.Entry(apart).State = EntityState.Unchanged;
                    MembersOf(found).Add(apart);
                }
                found.Promote(member!.Value);
                break;
            }
            case "read-then-remove":
            {
                await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await FindAsync(team, ct)).Remove(member.Value);
                break;
            }
            case "reload-then-add":
            {
                var found = await FindAsync(team, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                await db.Entry(found).ReloadAsync(ct);
                found.Add(other!.Value, "late@example.com");
                break;
            }
            case "members-then-team":
            {
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ToListAsync(ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct)).Add(other!.Value, "late@example.com");
                break;
            }
            case "two-teams-one-partial":
            {
                // The whole one: its members read before it, then it, renamed.
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ToListAsync(ct);
                (await FindAsync(team, ct)).Rename("renamed");
                // The other without one of its members.
                (await db.Set<Team>().Include(t => t.Members.Where(m => m.Id != member)).SingleAsync(t => t.Id == new TeamId(other!.Value), ct)).Rename("renamed");
                break;
            }
            case "load-then-add":
            {
                var found = await FindAsync(team, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                found.Add(other!.Value, "late@example.com");
                break;
            }
            case "read-then-add":
            {
                await db.Set<Sample.Domain.Member>().SingleAsync(m => m.Id == member, ct);
                Interleave.Read(member!.Value).SetResult();
                await Interleave.Committed(member.Value).Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                (await FindAsync(team, ct)).Add(other!.Value, "late@example.com");
                break;
            }
            case "remove-partial":
                // Removed without its members loaded: the store's cascade would take rows the save never saw.
                db.Remove(await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct));
                break;
            case "remove-whole":
                db.Remove(await FindAsync(team, ct));
                break;
            case "update-through-projection":
                await db.Set<Team>().Where(t => t.Id == team).SelectMany(t => t.Members, (t, m) => new { t, m })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.m.Lead, true), ct);
                break;
            case "set-team-from-member":
                // A team's own column, set from one member's value: what it decides from that row isn't held to the row's version.
                await db.Set<Team>().Where(t => t.Id == team).Select(t => new { Team = t, Member = t.Members.OrderBy(m => m.Email).First() })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Team.Name, x => x.Member.Email), ct);
                break;
            case "update-team-through-projection":
                // A team's own column, set from what's counted of its members: the setter names the team alone.
                await db.Set<Team>().Where(t => t.Id == team).Select(t => new { Team = t, MemberCount = t.Members.Count })
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Team.Name, x => x.MemberCount > 0 ? "occupied" : "empty"), ct);
                break;
            case "loaded-whole":
            {
                var found = await db.Set<Team>().IgnoreAutoIncludes().SingleAsync(t => t.Id == team, ct);
                await db.Entry(found).Collection(t => t.Members).LoadAsync(ct);
                found.Add(other!.Value, "x@example.com");
                break;
            }
            case "move-by-key":
            {
                await FindAsync(new TeamId(other!.Value), ct);
                var moving = (await FindAsync(team, ct)).Members.Single(m => m.Id == member);
                db.Entry(moving).Property(m => m.TeamId).CurrentValue = new TeamId(other.Value);
                break;
            }
            case "move-by-collection":
            {
                var to = await FindAsync(new TeamId(other!.Value), ct);
                var from = await FindAsync(team, ct);
                var moving = from.Members.Single(m => m.Id == member);
                MembersOf(from).Remove(moving);
                MembersOf(to).Add(moving);
                break;
            }
            case "update-members":
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ExecuteUpdateAsync(s => s.SetProperty(m => m.Lead, true), ct);
                break;
            case "delete-members":
                await db.Set<Sample.Domain.Member>().Where(m => m.TeamId == team).ExecuteDeleteAsync(ct);
                break;
            case "update-teams":
                await db.Set<Team>().Where(t => t.Id == team).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, "set-based"), ct);
                break;
            default:
                throw new InvalidOperationException($"No such act: {act}.");
        }
    }
}
