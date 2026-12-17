using Levee.Admin;

// The operations invitations contribute to Levee's administration, handled here.
[assembly: Levee.LeveeHandles(typeof(ListInvitations))]
[assembly: Levee.LeveeHandles(typeof(InviteMember))]
[assembly: Levee.LeveeHandles(typeof(RevokeInvitation))]

namespace Levee.Invitations;

internal sealed class ListInvitationsHandler(IInvitations invitations) : IOperationHandler<ListInvitations, IReadOnlyList<InvitationListed>>
{
    public async Task<Result<IReadOnlyList<InvitationListed>>> HandleAsync(ListInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<InvitationListed>>.Success([.. (await invitations.ListAsync(operation.Organization, ct)).Select(i =>
            new InvitationListed(i.Id, i.Address, i.Role, i.InvitedBy, i.InvitedAt, i.ExpiresAt, i.State.ToString().ToLowerInvariant(), i.EndedAt))]);
}

internal sealed class InviteMemberHandler(IInvitations invitations, LeveeOptions options) : IOperationHandler<InviteMember, Guid>
{
    /// <summary>The longest an invitation of Levee's administration waits.</summary>
    internal const int LongestDays = 30;

    public async Task<Result<Guid>> HandleAsync(InviteMember operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Days is < 1 or > LongestDays)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"An invitation waits 1 to {LongestDays} days.");
        }
        if (!options.Roles.Declares(operation.Role))
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"'{operation.Role}' is no role: one of {string.Join(", ", options.Roles.Names)}.");
        }
        var invited = await invitations.InviteAsync(operation.Organization, operation.Address, operation.Role, context.Now.AddDays(operation.Days), ct);
        return invited.IsSuccess ? invited.Value.Id : invited.Error;
    }
}

internal sealed class RevokeInvitationHandler(IInvitations invitations) : IOperationHandler<RevokeInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.RevokeAsync(operation.Organization, operation.Invitation, ct);
}
