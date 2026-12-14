using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.Invitations;

/// <summary>An invitation accepted by the invitee's joining write, through the module's functions, as Levee's core opens its unit of work.</summary>
internal sealed class PostgresInvitationAcceptance : IInvitationAcceptance
{
    public async Task<(string Role, bool Joined)> AcceptAsync(DbContext db, JoinRequest join, string? parent, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        var made = await (parent is not null
            ? db.Database.SqlQuery<JoinRow>(FormattableStringFactory.Create(
                $"select o_role as \"Role\", o_joined as \"Joined\" from {schema}.levee_parent_invitation_accept({{0}}, {{1}}, {{2}}, {{3}})",
                parent, join.Addresses, join.Roles, join.Top))
            : db.Database.SqlQuery<JoinRow>(FormattableStringFactory.Create(
                $"select o_role as \"Role\", o_joined as \"Joined\" from {schema}.levee_invitation_accept({{0}}, {{1}}, {{2}})",
                join.Addresses, join.Roles, join.Top))).SingleAsync(ct);
        return (made.Role, made.Joined);
    }

    private sealed class JoinRow
    {
        public string Role { get; init; } = "";
        public bool Joined { get; init; }
    }
}

/// <summary>What's pending to a person's verified addresses, partitions' and parents', read in the statement that reads their memberships.</summary>
internal sealed class PostgresInvitationStanding : IInvitationStanding
{
    public string Arms(string schema, bool parents) =>
        $"union all select false, id, partition, role, expires_at from {schema}.levee_invitation_mine({{0}})"
        + (parents ? $"\nunion all select true, id, parent, role, expires_at from {schema}.levee_parent_invitation_mine({{0}})" : "");
}
