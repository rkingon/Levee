using System.Text.RegularExpressions;

namespace Levee;

/// <summary>What a <see cref="QuotaAttribute"/> may be declared on, and how: judged as the catalog is built.</summary>
internal static partial class Quotas
{
    /// <summary>The longest window: a month's, so a count's row is never kept past one.</summary>
    public const int LongestWindow = 31 * 24 * 60 * 60;

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial Regex Named();

    /// <summary>Why <paramref name="operation"/>'s quota can't be counted, or null.</summary>
    public static string? Unfit(OperationDescriptor operation)
    {
        if (operation.Quota is not { } quota)
        {
            return null;
        }
        string? why = quota switch
        {
            _ when operation.Streams => "it streams, and a subscription is a stream held open, not a call to count",
            _ when !Named().IsMatch(quota.Name) => $"its name '{quota.Name}' isn't lowercase and dotted",
            { Limit: < 1 } => $"its Limit is {quota.Limit}, and a quota allows at least one call",
            { WindowSeconds: < 1 or > LongestWindow } => $"its WindowSeconds is {quota.WindowSeconds}, outside 1 to {LongestWindow} (31 days)",
            { By: QuotaBy.Scope } when operation.Platform || operation.Unscoped || operation.Level == ScopeLevel.Parent =>
                "it counts by scope, and it runs in no partition's",
            { By: not (QuotaBy.Subject or QuotaBy.Scope) } => $"its By is {(int)quota.By}, which isn't a QuotaBy",
            { WhenUncounted: not (Uncounted.Refuse or Uncounted.Allow) } => $"its WhenUncounted is {(int)quota.WhenUncounted}, which isn't an Uncounted",
            { WhenUncounted: Uncounted.Allow } when !operation.ReadOnly =>
                "it declares WhenUncounted = Allow, but a write's count is taken in its own transaction, so it's never uncounted",
            _ => null,
        };
        return why is null ? null : QuotaChecks.Unfit.Format(operation.Name, quota.Name, why);
    }

    /// <summary>Each quota several operations name, declared differently by any of them.</summary>
    public static IEnumerable<string> Disagreeing(IEnumerable<OperationDescriptor> operations) =>
        operations.Where(o => o.Quota is not null).GroupBy(o => o.Quota!.Name, StringComparer.Ordinal)
            .Where(g => g.Select(o => (o.Quota!.By, o.Quota.Limit, o.Quota.WindowSeconds)).Distinct().Count() > 1)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => QuotaChecks.Disagree.Format(g.Key, string.Join("; ", g.OrderBy(o => o.Name, StringComparer.Ordinal)
                .Select(o => $"{o.Name}: By = QuotaBy.{o.Quota!.By}, Limit = {o.Quota.Limit}, WindowSeconds = {o.Quota.WindowSeconds}"))));
}

internal static class QuotaChecks
{
    private const string Area = "Operations";

    public static readonly StartupCheck Unfit = new(Area,
        "{0} is counted against the quota {1}, but {2}. Fix: [Quota(\"<your.quota>\", By = QuotaBy.Subject, Limit = <YourLimit>, WindowSeconds = <YourWindow>)] "
        + "on an operation that answers once; By = QuotaBy.Scope only where it runs in a tenant's scope, and WhenUncounted = Uncounted.Allow only on a read.");

    public static readonly StartupCheck Disagree = new(Area,
        "The quota {0} is declared differently by the operations that share it ({1}), so whose limit a call is held to would depend "
        + "on which one counted first. Fix: declare it alike on each, or give each limit a name of its own.");
}
