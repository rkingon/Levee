using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
            { By: QuotaBy.Parent } when operation.Platform || operation.Unscoped => "it counts by its parent, and it runs under none",
            { By: not (QuotaBy.Subject or QuotaBy.Scope or QuotaBy.Member or QuotaBy.Parent or QuotaBy.Platform) } => $"its By is {(int)quota.By}, which isn't a QuotaBy",
            { By: not QuotaBy.Member, Member: { } named } => $"it names Member = {named}, which only By = QuotaBy.Member counts by",
            { By: QuotaBy.Member, Member: null } => "it counts by a member and names none",
            { By: QuotaBy.Member } when operation.Level == ScopeLevel.Parent => "it counts by a member at its parent's level, where no one scope keeps its count",
            { By: QuotaBy.Member } when Uncountable(operation.InputType, quota.Member!) is { } member => member,
            { WhenUncounted: not (Uncounted.Refuse or Uncounted.Allow) } => $"its WhenUncounted is {(int)quota.WhenUncounted}, which isn't an Uncounted",
            { WhenUncounted: Uncounted.Allow } when !operation.ReadOnly =>
                "it declares WhenUncounted = Allow, but a write's count is taken in its own transaction, so it's never uncounted",
            _ => null,
        };
        return why is null ? null : QuotaChecks.Unfit.Format(operation.Name, quota.Name, why);
    }

    /// <summary>
    /// Each quota several operations name, declared differently by any of them. By member, they count one value alike only
    /// of one type, in one kind of place: a count kept per tenant can't be one kept across the platform.
    /// </summary>
    public static IEnumerable<string> Disagreeing(IEnumerable<OperationDescriptor> operations) =>
        operations.Where(o => o.Quota is not null).GroupBy(o => o.Quota!.Name, StringComparer.Ordinal)
            .Where(g => g.Select(o => (o.Quota!.By, o.Quota.Limit, o.Quota.WindowSeconds, Counted(o))).Distinct().Count() > 1)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => QuotaChecks.Disagree.Format(g.Key, string.Join("; ", g.OrderBy(o => o.Name, StringComparer.Ordinal)
                .Select(o => $"{o.Name}: By = QuotaBy.{o.Quota!.By}{Of(o)}, Limit = {o.Quota.Limit}, WindowSeconds = {o.Quota.WindowSeconds}"))));

    private static (Type?, string?) Counted(OperationDescriptor operation) =>
        operation.Quota!.By == QuotaBy.Member ? (Property(operation.InputType, operation.Quota.Member)?.PropertyType, RunsIn(operation)) : default;

    private static string Of(OperationDescriptor operation) =>
        operation.Quota!.By == QuotaBy.Member && Property(operation.InputType, operation.Quota.Member) is { } property
            ? $", Member = {property.Name} ({property.PropertyType.Name}, {RunsIn(operation)})"
            : "";

    // Unscoped and platform both count where no scope is, so one name shared by both would let anyone spend the platform's count.
    private static string RunsIn(OperationDescriptor operation) => operation.Platform ? "platform" : operation.Unscoped ? "unscoped" : "in a scope";

    private static readonly Type[] Scalars = [typeof(string), typeof(Guid), typeof(int), typeof(long)];

    private static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> Properties = new();

    /// <summary>The input's public property the serializer reads and writes as <paramref name="member"/>, or null.</summary>
    private static PropertyInfo? Property(Type input, string? member) => member is null ? null : Properties.GetOrAdd((input, member), static key =>
        LeveeJson.Options.GetTypeInfo(key.Item1).Properties.Select(p => p.AttributeProvider).OfType<PropertyInfo>()
            .FirstOrDefault(p => p.Name == key.Item2 && p.GetMethod is { IsPublic: true, IsStatic: false }));

    /// <summary>Why <paramref name="member"/> of <paramref name="input"/> can't be counted by, or null.</summary>
    private static string? Uncountable(Type input, string member)
    {
        if (Property(input, member) is not { } property)
        {
            return $"its Member {member} is no property of {input.Name} its wire carries";
        }
        var info = LeveeJson.Options.GetTypeInfo(input).Properties.First(p => Equals(p.AttributeProvider, property));
        var type = property.PropertyType;
        if (Nullable.GetUnderlyingType(type) is not null || info.IsGetNullable)
        {
            return $"its Member {member} is nullable, and a value that isn't sent has nothing to count by";
        }
        var wire = type.GetCustomAttribute<ValueObjectAttribute>()?.Wire ?? type;
        return Scalars.Contains(wire) ? null
            : $"its Member {member} is a {type.Name}, and only a string, Guid, int or long, or a value object written as one, is one value however it's sent";
    }

    /// <summary>
    /// The SHA-256 of what <paramref name="operation"/>'s quota counts by: its member's text, written as Levee writes its
    /// declared scalar (a string as it reads, a Guid lower case, an integer's digits), so values that read alike count alike.
    /// The database keys it: the value never leaves the Host. Null when the member is null.
    /// </summary>
    public static byte[]? Digest(OperationDescriptor descriptor, IOperation operation)
    {
        var property = Property(descriptor.InputType, descriptor.Quota!.Member)!;
        var wire = property.PropertyType.GetCustomAttribute<ValueObjectAttribute>()?.Wire ?? property.PropertyType;
        JsonElement written;
        try
        {
            if (property.GetValue(operation) is not { } value)
            {
                return null;
            }
            written = JsonSerializer.SerializeToElement(value, property.PropertyType, LeveeJson.Options);
        }
        // Not wrapped, whatever it is: what a converter throws may say the value it's handed. Nothing here awaits,
        // so no caller's cancellation is among them.
        catch (Exception e)
        {
            throw new InvalidOperationException(QuotaChecks.Unwritten.Format(descriptor.Name, property.PropertyType.Name, wire.Name, $"nothing, throwing {e.GetType().Name}"));
        }
        string text;
        if (wire == typeof(string) && written.ValueKind == JsonValueKind.String)
        {
            text = written.GetString()!;
        }
        else if (wire == typeof(Guid) && written.ValueKind == JsonValueKind.String && written.TryGetGuid(out var guid))
        {
            text = guid.ToString("D");
        }
        else if (wire == typeof(int) && written.ValueKind == JsonValueKind.Number && written.TryGetInt32(out var small))
        {
            text = small.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (wire == typeof(long) && written.ValueKind == JsonValueKind.Number && written.TryGetInt64(out var large))
        {
            text = large.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            throw new InvalidOperationException(QuotaChecks.Unwritten.Format(descriptor.Name, property.PropertyType.Name, wire.Name, $"a {written.ValueKind} that doesn't read back as one"));
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes(text));
    }
}

/// <summary>A count by parent taken where the call runs under none: nothing to count by, so the call is refused, never let through uncounted.</summary>
internal sealed class NoParentToCountException(Exception? cause) : Exception("A quota counted by its parent was taken under none.", cause);

internal static class QuotaChecks
{
    private const string Area = "Operations";

    public static readonly StartupCheck Unfit = new(Area,
        "{0} is counted against the quota {1}, but {2}. Fix: [Quota(\"<your.quota>\", By = QuotaBy.Subject, Limit = <YourLimit>, WindowSeconds = <YourWindow>)] "
        + "on an operation that answers once; By = QuotaBy.Scope only where it runs in a tenant's scope, By = QuotaBy.Parent only where it runs in a "
        + "partition's scope or at its parent's level, By = QuotaBy.Member with "
        + "Member = nameof(<YourInput>.<YourMember>) only of a string, Guid, int or long (or a value object written as one) that's never null, "
        + "and WhenUncounted = Uncounted.Allow only on a read.");

    public static readonly RunTimeCheck Unwritten = new(Area,
        "{0}'s quota counts by a {1}, which declares it's written as a {2}, but its converter wrote {3}, so what it counts by isn't "
        + "one value however it's sent. Fix: write the scalar its [ValueObject(typeof({2}))] declares.");

    public static readonly StartupCheck Disagree = new(Area,
        "The quota {0} is declared differently by the operations that share it ({1}), so whose limit a call is held to would depend "
        + "on which one counted first. Fix: declare it alike on each, or give each limit a name of its own.");
}

/// <summary>The quota limit an operation is held to where a module decides it: Levee.Plans's, by the partition's plan.</summary>
internal interface IQuotaLimits
{
    /// <summary>
    /// <paramref name="quota"/>'s limit for this call, read in its own transaction; null for the declared
    /// <see cref="QuotaAttribute.Limit"/>. A throw refuses the call, whatever the quota declares of a count it can't take.
    /// </summary>
    ValueTask<int?> LimitAsync(QuotaAttribute quota, OperationContext context, CancellationToken ct);
}
