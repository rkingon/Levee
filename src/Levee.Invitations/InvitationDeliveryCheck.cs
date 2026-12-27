using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Invitations;

/// <summary>
/// An invitation's delivery, held as the Host starts, beside the module's schema: the app's operation in the catalog and
/// handled, internal and of no one's scope, one a job may run, the address it's made with carried to it and kept out of the
/// audit, and jobs to enqueue it with; and a parent's declared where the staff's invite to an organization is served beside a
/// partition's.
/// </summary>
internal sealed class InvitationDeliveryCheck(InvitationOptions invitations, OperationCatalog catalog, IServiceProviderIsService known, IServiceProvider services)
    : IModuleCheck
{
    public Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct)
    {
        List<string> problems = [];
        foreach (var (delivery, declared) in new[] { (invitations.Delivery, nameof(InvitationOptions.Deliver)), (invitations.ParentDelivery, nameof(InvitationOptions.DeliverToParents)) })
        {
            if (delivery is null)
            {
                continue;
            }
            var name = delivery.Operation.Name;
            var descriptor = catalog.Find(delivery.Operation);
            if (descriptor is null || !known.IsService(typeof(IOperationHandler<,>).MakeGenericType(delivery.Operation, typeof(Unit))))
            {
                problems.Add(InvitationChecks.DeliveryUnknown.Format(name, declared));
            }
            else if (!descriptor.Internal || !descriptor.Unscoped || descriptor.Platform)
            {
                problems.Add(InvitationChecks.DeliveryMisdeclared.Format(name, declared));
            }
            else if (Queued.Refusal(name, descriptor.Idempotency, descriptor.Streams) is { } unqueued)
            {
                problems.Add(InvitationChecks.DeliveryUnqueued.Format(name, declared, unqueued));
            }
            else if (Unmarked(delivery, declared == nameof(InvitationOptions.DeliverToParents) ? ScopeLevel.Parent : ScopeLevel.Partition) is { } why)
            {
                problems.Add(InvitationChecks.DeliveryUnmarked.Format(name, why, declared));
            }
            if (services.GetService<IPlatformJobs>() is null)
            {
                problems.Add(InvitationChecks.DeliveryWithoutJobs.Format("LeveeOptions.Invitations", name, declared));
            }
        }
        if (invitations is { Delivery: { } partitions, ParentDelivery: null } && catalog.Find(typeof(Levee.Admin.InviteMember)) is { } staff)
        {
            problems.Add(InvitationChecks.ParentUndelivered.Format(staff.Name, partitions.Operation.Name));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }

    private static readonly IReadOnlySet<MembershipRole> Sample = new HashSet<MembershipRole> { "role" };

    /// <summary>Why the operation made for an invitation doesn't carry its address to the handler, or keeps it in the audit; null when it holds.</summary>
    internal static string? Unmarked(InvitationDeliverer delivery, ScopeLevel level = ScopeLevel.Partition)
    {
        const string first = "first@example.test", second = "second@example.test";
        var made = delivery.Make(new InvitationDelivery(Guid.Empty, first, "partition", Sample, DateTimeOffset.UnixEpoch, "inviter") { Level = level, RoleNames = ["role"] });
        if (made.GetType() != delivery.Operation)
        {
            return $"is made as {made.GetType().Name}, not the declared {delivery.Operation.Name}";
        }
        if (!System.Text.Json.JsonSerializer.Serialize(made, delivery.Operation, LeveeJson.Options).Contains(first, StringComparison.Ordinal))
        {
            return "is made without the invitation's address, so it would be sent to no one";
        }
        var other = delivery.Make(new InvitationDelivery(Guid.Empty, second, "partition", Sample, DateTimeOffset.UnixEpoch, "inviter") { Level = level, RoleNames = ["role"] });
        var redacted = LeveeJson.Redact(made, delivery.Operation);
        return redacted.Contains(first, StringComparison.Ordinal) || redacted != LeveeJson.Redact(other, delivery.Operation)
            ? "keeps the address in a member the audit records whole"
            : null;
    }
}
