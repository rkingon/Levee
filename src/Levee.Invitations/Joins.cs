using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.Invitations;

/// <summary>An invitation accepted by the invitee's joining write, through the module's functions, as Levee's core opens its unit of work.</summary>
internal sealed class PostgresInvitationAcceptance : IInvitationAcceptance
{
    public async Task<(string[] Roles, bool Joined)> AcceptAsync(DbContext db, JoinRequest join, string? parent, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        if (parent is null && join.Invitation is { } named && await AddressedAsync(db, schema, named, join.Addresses, ct) is { } address)
        {
            throw new OperationRefusedException(Error.Forbidden(LeveeErrors.InvitationAnotherAddress,
                $"This invitation is for {Addresses.Masked(address)}, which isn't an address this account holds. Fix: sign in as the account that holds it."));
        }
        var made = await (parent is not null
            ? db.Database.SqlQuery<JoinRow>(FormattableStringFactory.Create(
                $"select o_roles as \"Roles\", o_joined as \"Joined\" from {schema}.levee_parent_invitation_accept({{0}}, {{1}}, {{2}}, {{3}})",
                parent, join.Addresses, join.Roles, join.Top))
            : db.Database.SqlQuery<JoinRow>(FormattableStringFactory.Create(
                $"select o_roles as \"Roles\", o_joined as \"Joined\" from {schema}.levee_invitation_accept({{0}}, {{1}}, {{2}})",
                join.Addresses, join.Roles, join.Top))).SingleAsync(ct);
        return (made.Roles, made.Joined);
    }

    /// <summary>The address the joining partition's invitation <paramref name="id"/> is pending to, where it's none of the person's; read before anything is joined.</summary>
    private static async Task<string?> AddressedAsync(DbContext db, string schema, Guid id, string[] addresses, CancellationToken ct) =>
        await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
            $"select {schema}.levee_invitation_addressed({{0}}, {{1}}) as \"Value\"", id, addresses)).SingleAsync(ct);

    private sealed class JoinRow
    {
        public string[] Roles { get; init; } = [];
        public bool Joined { get; init; }
    }
}
