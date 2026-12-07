using Levee;

namespace Sample.Contracts;

public sealed record MemberView(Guid Id, string Email, bool Lead);

public sealed record TeamView(Guid Id, string Name, uint Version, IReadOnlyList<MemberView> Members);

[Operation("teams.form", "member", Summary = "Forms a team with no members.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record FormTeam(Guid Id, string Tenant, string Name) : IOperation<TeamView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("teams.add_member", "member", Summary = "Adds a member to a team.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Errors = ["team.missing", "member.taken"])]
public sealed record AddMember(Guid Team, string Tenant, Guid Member, [property: Personal] string Email) : IOperation<TeamView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("teams.remove_member", "member", Summary = "Takes a member off a team.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Errors = ["team.missing", "team.lead"])]
public sealed record RemoveMember(Guid Team, string Tenant, Guid Member) : IOperation<TeamView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("teams.get", "member", Summary = "A team and every member of it.", Errors = ["team.missing"])]
public sealed record GetTeam(Guid Team, string Tenant) : IOperation<TeamView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
