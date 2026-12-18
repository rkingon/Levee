using System.ComponentModel;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Levee.LeveeModule(typeof(Levee.Invitations.InvitationsModule), Levee.Invitations.InvitationsModule.ModuleName, Levee.Invitations.InvitationsSchema.Version,
    Provides = [typeof(Levee.IInvitations)])]

namespace Levee.Invitations;

/// <summary>
/// Invitations by address, a module of Levee's own: <see cref="IInvitations"/> on its tables, an invitation's acceptance by the
/// invitee's joining write (<c>Joins = Join.Invited</c>, decided by Levee's core), what's pending to a person beside their
/// memberships, and each invitation's delivery through the app's own operation, enqueued as the platform.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class InvitationsModule : LeveeModule, ISchemaModule
{
    internal const string ModuleName = "invitations";

    ModuleSchema ISchemaModule.Schema => new InvitationsSchema();

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        var invitations = options.Module<InvitationOptions>();
        services.AddSingleton(invitations);
        // In place of core's refusal, whichever of the two is registered first.
        services.Replace(ServiceDescriptor.Scoped<IInvitations, PostgresInvitations>());
        services.TryAddSingleton<IInvitationAcceptance, PostgresInvitationAcceptance>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleCheck, InvitationDeliveryCheck>());
        services.AddScoped<IOperationHandler<Levee.Admin.ListInvitations, IReadOnlyList<Levee.Admin.InvitationListed>>, ListInvitationsHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.InviteMember, Guid>, InviteMemberHandler>();
        services.AddScoped<IOperationHandler<Levee.Admin.RevokeInvitation, bool>, RevokeInvitationHandler>();
        // Its email carries the invitation, a secret for one person: captured under dev, shown only to the /codes lookup.
        foreach (var delivery in new[] { invitations.Delivery, invitations.ParentDelivery }.OfType<InvitationDeliverer>())
        {
            services.AddSingleton(new CodeBearingOperation(delivery.Operation));
        }
        // The sender runs its deliveries alone, granted them by type, the app's policy still deciding; none, with none configured.
        options.ModuleSenders.Add(InvitationSender.Subject);
        foreach (var delivery in new[] { invitations.Delivery, invitations.ParentDelivery }.OfType<InvitationDeliverer>())
        {
            options.ModuleSends.Add(new ModuleSend(InvitationSender.Subject, delivery.Operation));
        }
        // A parent's invitation is enqueued from the write at its level that invites, as the platform's sender alone.
        if (invitations.ParentDelivery is { } parents)
        {
            options.ParentWriteJobs.Add(new ParentWriteJob(InvitationSender.Principal, parents.Operation));
        }
    }
}
