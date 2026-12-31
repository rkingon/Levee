using Microsoft.Extensions.DependencyInjection;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>A person, as Levee.Identity asks after their memberships before any operation of theirs runs.</summary>
    internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;

    /// <summary>
    /// The access words <paramref name="subject"/> holds in <paramref name="partition"/>, read as their own unit opens there: what
    /// their roles there and their organization's grant together, as the dispatcher holds them; null when they're no member of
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
            return Held(unit)?.Access;
        }
    }

    /// <summary>
    /// The access words <paramref name="subject"/> holds at <paramref name="parent"/>'s level, read as their own unit opens there:
    /// what their roles in its membership grant, as the dispatcher holds them there; null when they're no member of it. What a
    /// consent at the parent grants of the words asked, and the most any call under it holds. A failure to read is thrown.
    /// </summary>
    internal async Task<IReadOnlySet<string>?> ParentMemberGrantsAsync(string subject, string parent, CancellationToken ct)
    {
        await using var services = OwnedScope.Of(scopes, log, "a member's roles at a parent");
        var factory = services.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
        IUnitOfWork unit;
        try
        {
            unit = await factory.BeginAsync(new WorkScope(null, ReadOnly: true) { Parent = parent }, new Member(subject), Unwitnessed.Instance, ct);
        }
        catch (Exception e) when (factory.Classify(e) is { Code: LeveeErrors.NotAMember })
        {
            return null;
        }
        await using (unit)
        {
            return Held(unit)?.Access;
        }
    }

    /// <summary>The parents <paramref name="subject"/> is a member of, read as their own unscoped unit: none where the installation has no parents' memberships.</summary>
    internal async Task<IReadOnlyList<string>> MemberParentsAsync(string subject, CancellationToken ct) =>
        [.. (await MemberStandingAsync(subject, [], ct)).Memberships.Where(m => m.Level == ScopeLevel.Parent).Select(m => m.Partition)];

    /// <summary><paramref name="subject"/>'s partitions, each with their roles, read as their own unscoped unit.</summary>
    internal Task<IReadOnlyList<Membership>> MemberPartitionsAsync(string subject, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's partitions",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().MineAsync(token), ct);

    /// <summary>
    /// The partitions <paramref name="subject"/> reaches, read as their own unscoped unit: <paramref name="named"/> those of them
    /// asked after; every one they hold a membership of their own in, unless <paramref name="limit"/> is 0; and a page of at most
    /// <paramref name="limit"/> of those reached through a parent alone, after <paramref name="after"/>. Null where the
    /// installation can't answer it (its schema from before 0.33.0, or its grants not run since), asked afresh each time.
    /// </summary>
    internal Task<MemberReach?> MemberReachAsync(string subject, IReadOnlyCollection<string> named, ReachCursor? after, int limit, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's reach",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().ReachAsync(named, after, limit, token), ct);

    /// <summary>
    /// <paramref name="subject"/>'s memberships, a parent's included, and the invitations pending to <paramref name="addresses"/>
    /// (their verified ones, canonical), read as their own unscoped unit: what the sign-in decision is asked with.
    /// </summary>
    internal Task<MemberStanding> MemberStandingAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct) =>
        InUnitAsync(new WorkScope(null, ReadOnly: true) { Unscoped = true }, new Member(subject), "a member's standing",
            (unit, token) => unit.GetRequiredService<IMemberPartitions>().StandingAsync(addresses, token), ct);

    /// <summary>The access words some operation of the catalog declares.</summary>
    internal bool Declares(string access) => catalog.All.Any(o => o.Access == access);

    /// <summary>An access word's line (<see cref="AccessWordAttribute"/>), for a page that asks a person to consent to it; null where none describes it.</summary>
    internal string? Line(string access) => catalog.AccessWords.GetValueOrDefault(access);
}

/// <summary>A person's own partitions, read in their unscoped unit (Levee's functions alone): the store's.</summary>
internal interface IMemberPartitions
{
    Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct);

    /// <summary>Their partitions and parents, and what's pending to <paramref name="addresses"/>, partitions' and parents'.</summary>
    Task<MemberStanding> StandingAsync(IReadOnlyList<string> addresses, CancellationToken ct);

    /// <summary>The partitions they reach, theirs and their parents': null where the installation has no way to read it.</summary>
    Task<MemberReach?> ReachAsync(IReadOnlyCollection<string> named, ReachCursor? after, int limit, CancellationToken ct);
}

internal sealed record MemberStanding(IReadOnlyList<Membership> Memberships, IReadOnlyList<PendingInvitation> Invitations);

/// <summary>
/// A partition a member reaches: by a membership of their own (<paramref name="Direct"/>), through <paramref name="Parent"/>'s
/// membership, or both; <paramref name="Parent"/> is null where they're no member of the partition's parent.
/// </summary>
internal sealed record Reached(string Partition, string? Parent, bool Direct);

/// <summary>Where a page of the partitions a member reaches through a parent continues from: after this one, by parent and key.</summary>
internal sealed record ReachCursor(string Parent, string Partition);

/// <summary>
/// The partitions asked after that a member reaches, those of their own, and a page of those through a parent alone;
/// <paramref name="Next"/> where there's more after it.
/// </summary>
internal sealed record MemberReach(IReadOnlyList<Reached> Named, IReadOnlyList<Reached> Own, IReadOnlyList<Reached> Page, ReachCursor? Next);
