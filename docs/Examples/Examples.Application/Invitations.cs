using Examples.Contracts;
using Examples.Domain;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

// begin-snippet: tenant-founding-handler
internal sealed class FoundTenantHandler(ITeams teams) : IOperationHandler<FoundTenant, MyTenant>
{
    // Its caller is the tenant's owner already: what it writes is in the new tenant, by them, or nothing is.
    public Task<Result<MyTenant>> HandleAsync(FoundTenant operation, OperationContext context, CancellationToken ct)
    {
        teams.Add(Team.Form(new TeamId(context.NewId()), operation.Tenant, operation.Team));
        return Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Tenant, Roles.Named(context.Roles)));
    }
}
// end-snippet

// begin-snippet: invitation-handlers
internal sealed class InviteMemberHandler(IInvitations invitations) : IOperationHandler<InviteMember, TenantInvitation>
{
    // Answered alike whether or not anyone holds the address: Levee never looks.
    public async Task<Result<TenantInvitation>> HandleAsync(InviteMember operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, Roles.Of(operation.Roles), context.Now.AddDays(7), ct);
        return invited.IsSuccess ? Invitations.View(invited.Value) : invited.Error;
    }
}

internal sealed class MyInvitationsHandler(IInvitations invitations) : IOperationHandler<MyInvitations, IReadOnlyList<MyInvitation>>
{
    public async Task<Result<IReadOnlyList<MyInvitation>>> HandleAsync(MyInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyInvitation>>.Success([.. (await invitations.MineAsync(ct)).Select(i => new MyInvitation(i.Id, i.Partition, Roles.Named(i.Roles), i.ExpiresAt))]);
}

internal sealed class AcceptInvitationHandler : IOperationHandler<AcceptInvitation, MyTenant>
{
    // A member by the time it runs: the invitation was accepted as its unit of work opened.
    public Task<Result<MyTenant>> HandleAsync(AcceptInvitation operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<MyTenant>>(new MyTenant(operation.Tenant, Roles.Named(context.Roles)));
}
// end-snippet

internal sealed class DeclineInvitationHandler(IInvitations invitations) : IOperationHandler<DeclineInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(DeclineInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.DeclineAsync(operation.Invitation, ct);
}

internal sealed class ListInvitationsHandler(IInvitations invitations) : IOperationHandler<ListInvitations, IReadOnlyList<TenantInvitation>>
{
    public async Task<Result<IReadOnlyList<TenantInvitation>>> HandleAsync(ListInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<TenantInvitation>>.Success([.. (await invitations.ListAsync(ct)).Select(Invitations.View)]);
}

internal sealed class RevokeInvitationHandler(IInvitations invitations) : IOperationHandler<RevokeInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.RevokeAsync(operation.Invitation, ct);
}

// begin-snippet: invitation-delivery-handler
internal sealed class SendInvitationEmailHandler(IMailer mailer) : IOperationHandler<SendInvitationEmail, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendInvitationEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail(operation.Tenant, $"You're invited to {operation.Tenant}",
                $"Join as {operation.Roles} before {operation.Expires:d}: {Link(operation.Invitation, operation.To)}", operation.To),
            operation.SendId, ct);

    // Who it's for, as the provider's hint, and the invitation, which the page's accept names: signed in as another account, it says so.
    private static string Link(Guid invitation, string to) =>
        $"https://app.example/sign-in?returnUrl={Uri.EscapeDataString($"/invitations/{invitation}")}&loginHint={Uri.EscapeDataString(to)}";
}
// end-snippet

internal sealed class SendOrganizationInvitationEmailHandler(IMailer mailer) : IOperationHandler<SendOrganizationInvitationEmail, Unit>
{
    public Task<Result<Unit>> HandleAsync(SendOrganizationInvitationEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail(operation.Organization, $"You're invited to {operation.Organization}",
                $"Sign in with this address at https://app.example/invitations to join as {operation.Roles}, before {operation.Expires:d}.", operation.To),
            operation.SendId, ct);
}

internal static class Invitations
{
    public static TenantInvitation View(Invitation invitation) =>
        new(invitation.Id, invitation.Address, Roles.Named(invitation.Roles), invitation.ExpiresAt, (InvitationStatus)invitation.State);
}
