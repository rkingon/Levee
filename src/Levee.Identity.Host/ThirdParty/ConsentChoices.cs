using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// A key a member's consent may act at: a partition they reach, or one of its sub-scopes, <paramref name="Parent"/> the parent it's
/// reached through; or, at <see cref="ScopeLevel.Parent"/>, a parent they're a member of, its <paramref name="Key"/> what its
/// choice posts (<see cref="ThirdParty.ParentChoice"/>) and <paramref name="Parent"/> the parent itself.
/// </summary>
internal sealed record ConsentChoice(string Key, string? Parent, bool Direct, ScopeLevel Level = ScopeLevel.Partition);

/// <summary>
/// The keys a consent page offers: those named (the client's connection, the choice in hand) wherever they fall, then a page of
/// the rest; <paramref name="Next"/> where there's more after it.
/// </summary>
internal sealed record ConsentReach(IReadOnlyList<ConsentChoice> Choices, ReachCursor? Next);

/// <summary>
/// The partitions a member's consent may act in, read in their own unscoped unit: those they're a member of, every one, and a page
/// of those under a parent they're a member of, each with the sub-scopes offered. An installation that can't read a parent's reach (its schema
/// from before 0.33.0, or its grants not run since) offers their own partitions alone, as 0.32 did, and says so once.
/// </summary>
internal sealed partial class ConsentChoices(Dispatcher dispatcher, ILogger<ConsentChoices> log)
{
    /// <summary>
    /// How many partitions reached through a parent alone a page of the consent offers, each named by a read of the app's
    /// (<c>t.PartitionNames</c>); a member's own are on every page, all of them, as a page written before paging offers them.
    /// </summary>
    public const int PageSize = 50;

    /// <summary>How many of the partitions a client is connected at a page offers wherever they fall, the latest of them, beside the choice in hand.</summary>
    public const int Pinned = 10;

    private int warned;

    /// <param name="parents">Whether the parents <paramref name="subject"/> is a member of are choices too (<c>t.ParentConnections()</c>): on every page, after its partitions.</param>
    public async Task<ConsentReach> ReadAsync(string subject, IReadOnlyCollection<string> named, ReachCursor? after, SubscopeOffer offer, CancellationToken ct,
        bool parents = false)
    {
        var reached = await PartitionsAsync(subject, [.. named.Where(k => ThirdParty.ChosenParent(k) is null).Take(Pinned + 1)], after, offer, ct);
        if (!parents)
        {
            return reached;
        }
        var own = (await dispatcher.MemberParentsAsync(subject, ct)).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return reached with { Choices = [.. reached.Choices, .. own.Select(p => new ConsentChoice(ThirdParty.ParentChoice(p), p, Direct: true, ScopeLevel.Parent))] };
    }

    private async Task<ConsentReach> PartitionsAsync(string subject, IReadOnlyCollection<string> named, ReachCursor? after, SubscopeOffer offer, CancellationToken ct)
    {
        var partitions = named.Select(k => new WorkScope(k, ReadOnly: true).Partition!).Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<Reached> pinned, page;
        ReachCursor? next = null;
        if (Observed(await dispatcher.MemberReachAsync(subject, partitions, after, PageSize, ct)) is { } reach)
        {
            (pinned, page, next) = (reach.Named, [.. reach.Own, .. reach.Page], reach.Next);
        }
        else
        {
            page = [.. (await dispatcher.MemberPartitionsAsync(subject, ct)).Select(m => new Reached(m.Partition, null, Direct: true))];
            pinned = [.. page.Where(r => partitions.Contains(r.Partition, StringComparer.Ordinal))];
        }
        var reached = pinned.Where(Representable).ToDictionary(r => r.Partition, StringComparer.Ordinal);
        List<ConsentChoice> first = [.. named.Distinct(StringComparer.Ordinal)
            .Select(k => (Key: k, Scope: new WorkScope(k, ReadOnly: true)))
            .Where(k => reached.ContainsKey(k.Scope.Partition!) && offer.Holds(k.Scope))
            .Select(k => Choice(k.Key, reached[k.Scope.Partition!]))];
        var shown = first.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        return new([.. first, .. page.Where(Representable).SelectMany(r => Keys(r, offer)).Where(c => !shown.Contains(c.Key))], next);
    }

    /// <summary>Of <paramref name="partitions"/>, those <paramref name="subject"/> reaches now: what a partition's name is read for.</summary>
    public async Task<IReadOnlySet<string>> ReachedAsync(string subject, IReadOnlyCollection<string> partitions, CancellationToken ct) =>
        Observed(await dispatcher.MemberReachAsync(subject, partitions, after: null, limit: 0, ct)) is { } reach
            ? reach.Named.Select(r => r.Partition).ToHashSet(StringComparer.Ordinal)
            : (await dispatcher.MemberPartitionsAsync(subject, ct)).Select(m => m.Partition).Where(partitions.Contains).ToHashSet(StringComparer.Ordinal);

    /// <summary>Of <paramref name="parents"/>, those <paramref name="subject"/> is a member of now: what a parent's name is read for.</summary>
    public async Task<IReadOnlySet<string>> ParentsAsync(string subject, IReadOnlyCollection<string> parents, CancellationToken ct) =>
        (await dispatcher.MemberParentsAsync(subject, ct)).Where(parents.Contains).ToHashSet(StringComparer.Ordinal);

    // Whether the installation answered, said once each time it stops answering.
    private MemberReach? Observed(MemberReach? reach)
    {
        if (reach is not null)
        {
            Interlocked.Exchange(ref warned, 0);
        }
        else if (Interlocked.Exchange(ref warned, 1) == 0)
        {
            LogUnreachable(log);
        }
        return reach;
    }

    // A key a consent can act at, and one a sub-scope's key can be made of.
    private static bool Representable(Reached reached) =>
        !string.IsNullOrWhiteSpace(reached.Partition) && !reached.Partition.Contains(':', StringComparison.Ordinal);

    private static IEnumerable<ConsentChoice> Keys(Reached reached, SubscopeOffer offer) =>
        offer.Subscopes.Select(s => WorkScope.Partitioned(reached.Partition, s)).Prepend(offer.Partition ? reached.Partition : null).OfType<string>().Select(k => Choice(k, reached));

    private static ConsentChoice Choice(string key, Reached reached) => new(key, reached.Parent, reached.Direct);

    [LoggerMessage(LogLevel.Warning, "The consent page offers members only the partitions they hold a membership of their own in: this database can't read the "
        + "partitions a parent's membership reaches (levee_membership_reach, Levee 0.33.0), or the runtime role can't run it. Fix: a migration whose Up is "
        + "migrationBuilder.UpgradeLeveeSchema() (UpgradeLeveeSchema(\"<schema>\") where Levee is in a schema of the app's), then the Tool's grants.")]
    private static partial void LogUnreachable(ILogger logger);
}
