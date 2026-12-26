namespace Levee.Invitations;

internal static class InvitationChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck DeliveryUnknown = new(Area,
        "{0}, named by LeveeOptions.Invitations' {1}, isn't an operation of the catalog with a handler, so no invitation is delivered. "
        + "Fix: declare it in Contracts, [Operation(\"<your.name>\", \"<your-access>\", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)], and its handler in Application.");

    public static readonly RunTimeCheck InvitationByJoin = new(Area,
        "{0} joins its caller by an invitation (Joins = Join.Invited) and asked IInvitations to {1}: the accepting write joins and does nothing else. "
        + "Fix: {1} from a member's own write, whose role there grants it.");

    public static readonly StartupCheck DeliveryMisdeclared = new(Area,
        "{0}, named by LeveeOptions.Invitations' {1}, isn't declared as an invitation's delivery is sent. "
        + "Fix: declare it Internal = true, Unscoped = true; the module grants it to its sender alone, which the access policy accepts with its "
        + "_ when request.ModuleGranted => null arm.");

    public static readonly StartupCheck DeliveryUnqueued = new(Area,
        "{0}, named by LeveeOptions.Invitations' {1}, is enqueued as a job with each invitation, and Levee's jobs refuse it: {2} "
        + "Fix: declare what a repeat of it does, Idempotency.Idempotent (sent again, it sends nothing twice) or Idempotency.Conflicts (sent again, it's refused), an IOperation<Unit> that answers once.");

    public static readonly StartupCheck DeliveryUnmarked = new(Area,
        "{0}, named by LeveeOptions.Invitations' {2}, {1}. "
        + "Fix: carry the address in one member marked personal, public sealed record {0}([property: Personal] string To, string Partition, string Roles, DateTimeOffset Expires), made from invite.Address.");

    public static readonly StartupCheck DeliveryWithoutJobs = new(Area,
        "{0} declares {1} to deliver each invitation, and no jobs are registered to enqueue it with the invitation. "
        + "Fix: add Levee's jobs, builder.Services.AddLeveeOxbow(<YourJobsDataSource>).AddLeveeJobs(), or take {2}(...) out and let invitees find theirs (IInvitations.MineAsync).");

    public static readonly StartupCheck ParentUndelivered = new(Area,
        "{0} invites to an organization, and LeveeOptions.Invitations declares Deliver ({1}) for a partition's invitations alone, so an "
        + "organization's is made and never sent. Fix: declare its email apart, an operation of its own declared as {1} is, beside the partition's: "
        + "o.Invitations(i => i.Deliver(invite => new <YourSendInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(\", \", invite.RoleNames), invite.Expires, invite.InvitedBy))"
        + ".DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, string.Join(\", \", invite.RoleNames), invite.Expires, invite.InvitedBy))).");

    public static readonly RunTimeCheck InvitationOutsideHandler = new(Area,
        "IInvitations was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: invite in the handler of the partition's write, awaited before it returns.");

    public static readonly RunTimeCheck InvitationOutsidePartition = new(Area,
        "{0} asked IInvitations to {1} {2}: an invitation is a partition's or, at its level, a parent's. Fix: {3}.");

    public static readonly RunTimeCheck InvitationNotThePersons = new(Area,
        "{0} asked IInvitations to {1} as {2}{3}: a person's own invitations are read and declined by them, before they're in the partition. "
        + "Fix: send it as the member the Host made from the token (LeveeSignIn.Principal), from an operation declared [Operation(..., Unscoped = true{4})].");

    public static readonly RunTimeCheck InvitationsCached = new(Area,
        "{0} asked IInvitations for {1} from a [Cached] read, and an invitation expires with no write, so a kept answer would outlive it. "
        + "Fix: take [Cached] off the read.");

    public static readonly RunTimeCheck InvitedRoleUndeclared = new(Area,
        "{0} invited holding the role '{1}', which LeveeOptions.Membership doesn't declare, so accepting it would grant nothing of it. "
        + "Fix: invite holding declared roles alone ({2}).");

    public static readonly RunTimeCheck InvitedUntilPast = new(Area,
        "{0} invited until {1}, which isn't after the operation's time, so no one could accept it. "
        + "Fix: invite until a time ahead, context.Now.AddDays(<YourDays>).");

    public static readonly RunTimeCheck NamedParentNotInstalled = new(Area,
        "{0} asked {1} to {2} the parent {3}, and {4}'s Levee schema doesn't hold Levee's invitations (the module isn't installed, or from before "
        + "0.12.0), or the runtime role isn't granted their functions (an earlier release's grants rerun since), so nothing is changed. Fix: as the "
        + "schema's owner, run LeveeSchema.Modules(LeveeComposition.Modules), then the runtime role's grants (LeveeSchema.Grants, dotnet levee db grants).");
}
