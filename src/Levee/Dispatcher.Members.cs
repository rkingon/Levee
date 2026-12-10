using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>A person, as Levee.Identity asks after their memberships before any operation of theirs runs.</summary>
    internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;

    /// <summary>
    /// The access words <paramref name="subject"/> holds in <paramref name="partition"/>, read as their own unit opens there: their
    /// role's there and their organization's role's together, as the dispatcher holds them; null when they're no member of
    /// either. A failure to read is thrown, never answered as no membership.
    /// </summary>
    internal async Task<IReadOnlySet<string>?> MemberGrantsAsync(string subject, string partition, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, "a member's roles");
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        IUnitOfWork unit;
        try
        {
            unit = await factory.BeginAsync(new WorkScope(partition, ReadOnly: true), new Member(subject), Unwitnessed.Instance, ct);
        }
        catch (Exception e) when (factory.Classify(e) is { Code: LeveeErrors.NotAMember })
        {
            return null;
        }
        await using (unit)
        {
            return unit.MemberRole is null && unit.MemberParentRole is null ? null : options.Roles.GrantsOf(unit.MemberRole, unit.MemberParentRole);
        }
    }

    /// <summary><paramref name="subject"/>'s partitions, each with their role, read as their own unscoped unit.</summary>
    internal Task<IReadOnlyList<Membership>> MemberPartitionsAsync(string subject, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's partitions",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().MineAsync(token), ct);

    /// <summary>
    /// <paramref name="subject"/>'s memberships, a parent's included, and the invitations pending to <paramref name="addresses"/>
    /// (their verified ones, canonical), read as their own unscoped unit: what the sign-in decision is asked with.
    /// </summary>
    internal Task<MemberStanding> MemberStandingAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's standing",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().StandingAsync(addresses, token), ct);

    /// <summary>The access words some operation of the catalog declares.</summary>
    internal bool Declares(string access) => catalog.All.Any(o => o.Access == access);

    /// <summary>The operations' summaries for an access word, for a page that asks a person to consent to it.</summary>
    internal IReadOnlyList<string> Summaries(string access) =>
        [.. catalog.All.Where(o => o.Access == access && !o.Internal).Select(o => string.IsNullOrWhiteSpace(o.Summary) ? o.Name : o.Summary)];
}

/// <summary>A person's own partitions, read in their unscoped unit (Levee's functions alone): the store's.</summary>
internal interface IMemberPartitions
{
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);

    /// <summary>Their partitions and parents, and what's pending to <paramref name="addresses"/>, partitions' and parents'.</summary>
    Task<MemberStanding> StandingAsync(IReadOnlyList<string> addresses, CancellationToken ct);
}

internal sealed record MemberStanding(IReadOnlyList<Membership> Memberships, IReadOnlyList<PendingInvitation> Invitations);
