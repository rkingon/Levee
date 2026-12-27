using System.Collections.Concurrent;

namespace Levee.IntegrationTests;

/// <summary>Each person's confirmed addresses, as a provider would answer them.</summary>
internal sealed class ProbeAddresses : IVerifiedAddresses
{
    public static ConcurrentDictionary<string, string[]> Confirmed { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<VerifiedAddress>> OfAsync(VerifiedAddressRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<VerifiedAddress>>(Confirmed.TryGetValue(request.Subject, out var addresses)
            ? [.. addresses.Select(a => new VerifiedAddress(a, AddressVerification.Confirmed))]
            : []);
}

/// <summary>A person's new workspace and its first note, in one write: the founder becomes its owner as it opens.</summary>
[Operation("joining.found", "member.found", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found, Errors = ["probe.failed"])]
public sealed record FoundWorkspace(string Workspace, string Note, bool Fail = false) : IOperation<MemberSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class FoundWorkspaceHandler(IMembershipNotes notes) : IOperationHandler<FoundWorkspace, MemberSeen>
{
    public async Task<Result<MemberSeen>> HandleAsync(FoundWorkspace operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(context.NewId(), operation.Workspace, operation.Note, ct);
        return operation.Fail ? Error.Conflict("probe.failed", "Failed after founding.") : new MemberSeen(await notes.CountAsync(ct), RoleText.Of(context.Roles));
    }
}

/// <summary>The platform's write across every workspace: its audit names no scope.</summary>
[Operation("joining.seed_across", "member.seed", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SeedAcross(string Workspace, string Note) : IOperation<Unit>;

internal sealed class SeedAcrossHandler(IMembershipNotes notes) : IOperationHandler<SeedAcross, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SeedAcross operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(context.NewId(), operation.Workspace, operation.Note, ct);
        return Unit.Value;
    }
}

/// <summary>A person founding a workspace whose note lands in another: the database holds the write to the one founded.</summary>
[Operation("joining.found_elsewhere", "member.found", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundWritingElsewhere(string Workspace, string Elsewhere) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class FoundWritingElsewhereHandler(IMembershipNotes notes) : IOperationHandler<FoundWritingElsewhere, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FoundWritingElsewhere operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(context.NewId(), operation.Elsewhere, "astray", ct);
        return Unit.Value;
    }
}

public enum InviteState
{
    Pending,
    Accepted,
    Declined,
    Revoked,
    Expired,
}

public sealed record WorkspaceInvitation(Guid Id, [property: Personal] string Address, string Role, string InvitedBy, DateTimeOffset ExpiresAt, InviteState State)
{
    public static WorkspaceInvitation Of(Invitation invitation) => new(invitation.Id, invitation.Address, RoleText.Of(invitation.Roles)!, invitation.InvitedBy, invitation.ExpiresAt,
        (InviteState)invitation.State);
}

public sealed record MyInvitation(Guid Id, string Workspace, string Role);

[Operation("joining.invite", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record InviteByAddress(string Workspace, [property: Personal] string Address, string Role, int Days = 7) : IOperation<WorkspaceInvitation>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class InviteByAddressHandler(IInvitations invitations) : IOperationHandler<InviteByAddress, WorkspaceInvitation>
{
    public async Task<Result<WorkspaceInvitation>> HandleAsync(InviteByAddress operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, RoleText.Parse(operation.Role), context.Now.AddDays(operation.Days), ct);
        return invited.IsSuccess ? WorkspaceInvitation.Of(invited.Value) : invited.Error;
    }
}

/// <summary>A partition's operation declaring only a vendor's effect that invites: writable, and declaring no write.</summary>
[Operation("joining.invite_outside", "member.admin", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record InviteOutside(string Workspace, [property: Personal] string Address) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class InviteOutsideHandler(IInvitations invitations) : IOperationHandler<InviteOutside, string>
{
    public Task<Result<string>> HandleAsync(InviteOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => invitations.InviteAsync(operation.Address, ["reader"], context.Now.AddDays(7), ct));
}

[Operation("joining.revoke_invitation", "member.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeInvitation(string Workspace, Guid Id) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class RevokeInvitationHandler(IInvitations invitations) : IOperationHandler<RevokeInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.RevokeAsync(operation.Id, ct);
}

[Operation("joining.invitations", "member.read")]
public sealed record ListInvitations(string Workspace) : IOperation<IReadOnlyList<WorkspaceInvitation>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class ListInvitationsHandler(IInvitations invitations) : IOperationHandler<ListInvitations, IReadOnlyList<WorkspaceInvitation>>
{
    public async Task<Result<IReadOnlyList<WorkspaceInvitation>>> HandleAsync(ListInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<WorkspaceInvitation>>.Success([.. (await invitations.ListAsync(ct)).Select(WorkspaceInvitation.Of)]);
}

[Operation("joining.mine", "member.mine", Unscoped = true)]
public sealed record MyInvitations : IOperation<IReadOnlyList<MyInvitation>>;

internal sealed class MyInvitationsHandler(IInvitations invitations) : IOperationHandler<MyInvitations, IReadOnlyList<MyInvitation>>
{
    public async Task<Result<IReadOnlyList<MyInvitation>>> HandleAsync(MyInvitations operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyInvitation>>.Success([.. (await invitations.MineAsync(ct)).Select(i => new MyInvitation(i.Id, i.Partition, RoleText.Of(i.Roles)!))]);
}

[Operation("joining.decline", "member.mine", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DeclineInvitation(Guid Id) : IOperation<bool>;

internal sealed class DeclineInvitationHandler(IInvitations invitations) : IOperationHandler<DeclineInvitation, bool>
{
    public async Task<Result<bool>> HandleAsync(DeclineInvitation operation, OperationContext context, CancellationToken ct) =>
        await invitations.DeclineAsync(operation.Id, ct);
}

/// <summary>The person's own operation declaring only a vendor's effect that declines: writable, and declaring no write.</summary>
[Operation("joining.decline_outside", "member.mine", Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeclineOutside(Guid Id) : IOperation<string>;

internal sealed class DeclineOutsideHandler(IInvitations invitations) : IOperationHandler<DeclineOutside, string>
{
    public Task<Result<string>> HandleAsync(DeclineOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => invitations.DeclineAsync(operation.Id, ct));
}

/// <summary>Accepting the invitation to a workspace: the person joins as it opens, then reads what's there as a member.</summary>
[Operation("joining.accept", "member.join", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptInvitation(string Workspace) : IOperation<MemberSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class AcceptInvitationHandler(IMembershipNotes notes) : IOperationHandler<AcceptInvitation, MemberSeen>
{
    public async Task<Result<MemberSeen>> HandleAsync(AcceptInvitation operation, OperationContext context, CancellationToken ct) =>
        new MemberSeen(await notes.CountAsync(ct), RoleText.Of(context.Roles));
}

/// <summary>Accepting the invitation an email's link named: one to an address the caller doesn't hold says so.</summary>
[Operation("joining.accept_named", "member.join", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record AcceptNamedInvitation(string Workspace, Guid? Invitation) : IOperation<MemberSeen>, IScopedOperation, IAcceptsInvitation
{
    string IScopedOperation.ScopeKey => Workspace;
}

internal sealed class AcceptNamedInvitationHandler(IMembershipNotes notes) : IOperationHandler<AcceptNamedInvitation, MemberSeen>
{
    public async Task<Result<MemberSeen>> HandleAsync(AcceptNamedInvitation operation, OperationContext context, CancellationToken ct) =>
        new MemberSeen(await notes.CountAsync(ct), RoleText.Of(context.Roles));
}

/// <summary>An invitation's email, the app's own: what the vendor was handed, kept here.</summary>
[Operation("joining.send_invitation", "member.deliver", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendInvitation(Guid Invitation, [property: Personal] string To, string Workspace, string Role, string InvitedBy) : IOperation<Unit>;

internal sealed class SendInvitationHandler : IOperationHandler<SendInvitation, Unit>
{
    public static ConcurrentQueue<(SendInvitation Sent, string By, SubjectKind Kind)> Sent { get; } = new();

    public Task<Result<Unit>> HandleAsync(SendInvitation operation, OperationContext context, CancellationToken ct)
    {
        Sent.Enqueue((operation, context.Principal.Subject, context.Principal.Kind));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>An organization's invitation's email, the app's own and apart from a partition's: what the vendor was handed, kept here.</summary>
[Operation("joining.send_org_invitation", "member.deliver", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendOrgInvitation(Guid Invitation, [property: Personal] string To, string Organization, string Role, string InvitedBy) : IOperation<Unit>;

internal sealed class SendOrgInvitationHandler : IOperationHandler<SendOrgInvitation, Unit>
{
    public static ConcurrentQueue<(SendOrgInvitation Sent, string By, SubjectKind Kind)> Sent { get; } = new();

    public Task<Result<Unit>> HandleAsync(SendOrgInvitation operation, OperationContext context, CancellationToken ct)
    {
        Sent.Enqueue((operation, context.Principal.Subject, context.Principal.Kind));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>
/// A write at an organization's level enqueuing a platform job by hand: the organization's delivery as a sender only equal to
/// the invitations' own, or a partition's delivery as their own sender.
/// </summary>
[Operation("org_probe.org_hand_send", "org.admin", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HandSendAtOrg(string Organization, bool Forged) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class HandSendAtOrgHandler(IPlatformJobs jobs) : IOperationHandler<HandSendAtOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(HandSendAtOrg operation, OperationContext context, CancellationToken ct)
    {
        var enqueued = operation.Forged
            ? await jobs.EnqueueAsAsync(new SystemPrincipal(InvitationSender.Subject),
                new SendOrgInvitation(Guid.NewGuid(), "forged@example.test", operation.Organization, "owner", "ada"), null, ct)
            : await jobs.EnqueueAsAsync(InvitationSender.Principal,
                new SendInvitation(Guid.NewGuid(), "partition@example.test", operation.Organization, "owner", "ada"), null, ct);
        return enqueued.IsSuccess ? Unit.Value : enqueued.Error;
    }
}
