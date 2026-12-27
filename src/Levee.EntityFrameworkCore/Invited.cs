using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// How a person's joining write accepts an invitation (<c>Joins = Join.Invited</c>), as its unit of work opens, after the
/// partition's or the parent's turn: Levee.Invitations', where the app composes it. The join stays core's to decide; the
/// invitations it's decided against are the module's.
/// </summary>
internal interface IInvitationAcceptance
{
    /// <summary>Whether the caller joined <paramref name="parent"/> (or, null, the transaction's partition) by it, rather than was a member already.</summary>
    Task<bool> AcceptAsync(DbContext db, JoinRequest join, string? parent, CancellationToken ct);
}
