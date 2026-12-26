namespace Levee;

/// <summary>
/// How Levee's invitations are delivered, configured where the app composes its operations
/// (<c>AddLeveeOperations(configuration, o =&gt; o.Invitations(i =&gt; i.Deliver(...)))</c>). Without a delivery, an invitee finds
/// theirs once signed in (<see cref="IInvitations.MineAsync"/>).
/// </summary>
public sealed class InvitationOptions : LeveeModuleOptions
{
    public InvitationOptions()
        : base(Invitations.InvitationsModule.ModuleName)
    {
    }

    internal InvitationDeliverer? Delivery { get; private set; }

    internal InvitationDeliverer? ParentDelivery { get; private set; }

    /// <summary>
    /// Delivers each invitation to a partition (<see cref="IInvitations.InviteAsync(string, IReadOnlyCollection{MembershipRole}, DateTimeOffset, CancellationToken)"/>)
    /// through the app's own operation, so Levee picks no vendor: <paramref name="send"/> makes it from the invitation (an
    /// internal, unscoped operation, its address a <c>[property: Personal]</c>), and Levee enqueues it as a job with the
    /// invitation, as the platform (<see cref="InvitationSender.Subject"/>), so it's sent only if the invitation commits.
    /// </summary>
    public InvitationOptions Deliver<TOperation>(Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        Delivery = new(typeof(TOperation), invitation => send(invitation));
        return this;
    }

    /// <summary>
    /// Delivers each invitation to a parent (by a member's write at its level, or a platform write naming it) through the app's
    /// own operation, as <see cref="Deliver{TOperation}"/> does a partition's: made from the invitation, its
    /// <see cref="InvitationDelivery.Level"/> <see cref="ScopeLevel.Parent"/> and its <see cref="InvitationDelivery.Partition"/>
    /// the parent's key. Declared apart, so a partition's email is never sent for an organization.
    /// </summary>
    public InvitationOptions DeliverToParents<TOperation>(Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        ParentDelivery = new(typeof(TOperation), invitation => send(invitation));
        return this;
    }
}

/// <summary>The app's operation an invitation is delivered through, and how it's made from one.</summary>
internal sealed record InvitationDeliverer(Type Operation, Func<InvitationDelivery, IOperation<Unit>> Make);

public static class InvitationOptionsExtensions
{
    /// <summary>Configures Levee's invitations, a module of Levee's own the app composes by referencing Levee.Invitations.</summary>
    public static LeveeOptions Invitations(this LeveeOptions options, Action<InvitationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configure);
        configure(options.Module<InvitationOptions>());
        return options;
    }
}
