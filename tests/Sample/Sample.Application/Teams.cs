using Levee;
using Sample.Contracts;
using Sample.Domain;

namespace Sample.Application;

public interface ITeams : IRepository<Team>
{
    void Add(Team team);

    /// <summary>The team with every member it has.</summary>
    Task<Team?> FindAsync(TeamId id, CancellationToken ct);
}

internal static class TeamViews
{
    public static TeamView View(Team team) =>
        new(team.Id.Value, team.Name, team.Version, [.. team.Members.Select(m => new MemberView(m.Id, m.Email, m.Lead))]);

    public static Error Missing { get; } = Error.NotFound("team.missing", "There's no such team.");
}

internal sealed class FormTeamHandler(ITeams teams, IFlush flush) : IOperationHandler<FormTeam, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(FormTeam operation, OperationContext context, CancellationToken ct)
    {
        var team = Team.Form(new TeamId(operation.Id), operation.Tenant, operation.Name);
        teams.Add(team);
        await flush.FlushAsync(ct);
        return TeamViews.View(team);
    }
}

internal sealed class AddMemberHandler(ITeams teams, IFlush flush) : IOperationHandler<AddMember, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(AddMember operation, OperationContext context, CancellationToken ct)
    {
        if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team)
        {
            return TeamViews.Missing;
        }
        var added = team.Add(operation.Member, operation.Email);
        if (!added.IsSuccess)
        {
            return added.Error;
        }
        // Written inside the operation, so the view carries the team's version as the new member moved it.
        await flush.FlushAsync(ct);
        return TeamViews.View(team);
    }
}

internal sealed class RemoveMemberHandler(ITeams teams, IFlush flush) : IOperationHandler<RemoveMember, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(RemoveMember operation, OperationContext context, CancellationToken ct)
    {
        if (await teams.FindAsync(new TeamId(operation.Team), ct) is not { } team)
        {
            return TeamViews.Missing;
        }
        var removed = team.Remove(operation.Member);
        if (!removed.IsSuccess)
        {
            return removed.Error;
        }
        await flush.FlushAsync(ct);
        return TeamViews.View(team);
    }
}

internal sealed class GetTeamHandler(ITeams teams) : IOperationHandler<GetTeam, TeamView>
{
    public async Task<Result<TeamView>> HandleAsync(GetTeam operation, OperationContext context, CancellationToken ct) =>
        await teams.FindAsync(new TeamId(operation.Team), ct) is { } team ? TeamViews.View(team) : TeamViews.Missing;
}
