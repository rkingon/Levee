using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// How a person's joining write accepts an invitation (<c>Joins = Join.Invited</c>), as its unit of work opens, after the
/// partition's or the parent's turn: Levee.Invitations', where the app composes it. The join stays core's to decide; the
/// invitations it's decided against are the module's.
/// </summary>
internal interface IInvitationAcceptance
{
    /// <summary>The role the caller joins <paramref name="parent"/> (or, null, the transaction's partition) as, and whether they weren't a member already.</summary>
    Task<(string Role, bool Joined)> AcceptAsync(DbContext db, JoinRequest join, string? parent, CancellationToken ct);
}

/// <summary>
/// What's pending to a person, read in the same statement as their memberships (<see cref="PostgresMemberPartitions{TContext}.StandingAsync"/>):
/// Levee.Invitations', where the app composes it. Each arm answers <c>(Parent, Id, Partition, Role, ExpiresAt)</c>, its
/// addresses parameter <c>{0}</c>.
/// </summary>
internal interface IInvitationStanding
{
    /// <summary>The arms joined to the memberships' with <c>union all</c>, a parent's where the installation holds parents.</summary>
    string Arms(string schema, bool parents);
}

/// <summary>Levee.Invitations' port where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedInvitations(CurrentOperation current) : IInvitations
{
    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(InvitationChecks.Uncomposed.Format(Who, $"asked IInvitations to {what}"));

    public Task<Result<Invitation>> InviteAsync(string address, string role, DateTimeOffset expiresAt, CancellationToken ct) => throw Refused("invite");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke an invitation");

    public Task<IReadOnlyList<Invitation>> ListAsync(CancellationToken ct) => throw Refused("list invitations");

    public Task<IReadOnlyList<PendingInvitation>> MineAsync(CancellationToken ct) => throw Refused("list its own invitations");

    public Task<bool> DeclineAsync(Guid id, CancellationToken ct) => throw Refused("decline an invitation");

    public Task<Result<Invitation>> InviteAsync(string parent, string address, string role, DateTimeOffset expiresAt, CancellationToken ct) => throw Refused("invite");

    public Task<bool> RevokeAsync(string parent, Guid id, CancellationToken ct) => throw Refused("revoke an invitation");

    public Task<IReadOnlyList<Invitation>> ListAsync(string parent, CancellationToken ct) => throw Refused("list invitations");
}

/// <summary>Levee.Identity's staff where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedStaff(CurrentOperation current) : IStaff
{
    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(StaffChecks.Uncomposed.Format(Who, what));

    public Task<Result<StaffGrant>> GrantAsync(string address, CancellationToken ct) => throw Refused("grant staff");

    public Task<Result<StaffGrant>> GrantDomainAsync(string domain, CancellationToken ct) => throw Refused("grant staff");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke staff");

    public Task<IReadOnlyList<StaffGrant>> ListAsync(CancellationToken ct) => throw Refused("list staff");
}
