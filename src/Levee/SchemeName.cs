using System.Text.RegularExpressions;

namespace Levee;

/// <summary>
/// The name of a tenant's own sign-in provider, supplied as the app runs: <c>&lt;partition&gt;.&lt;provider&gt;</c>, the partition
/// its row is in and that row's own id. Sign-in reads the provider, its sealed client secret and its trust in that partition
/// alone, so the tenant's own writes keep its row in a table isolated as each of the tenant's is, and a name naming another
/// partition reads nothing of this one's.
/// </summary>
public static partial class SchemeName
{
    private const char Separator = '.';

    // A Guid as "D" writes it: what follows the separator is 36 characters, so the partition is what's before them.
    private const int Provider = 36;

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PartitionShape();

    /// <summary>
    /// The scheme's name of <paramref name="provider"/>'s row in <paramref name="partition"/>: a partition of lower-case letters,
    /// digits, <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 64, since the name is a segment of its
    /// callback's path.
    /// </summary>
    public static string Of(string partition, Guid provider)
    {
        ArgumentNullException.ThrowIfNull(partition);
        if (!PartitionShape().IsMatch(partition))
        {
            throw new ArgumentException($"'{partition}' can't name a scheme's partition: lower-case letters, digits, - and _, starting with a letter or a digit, at most 64.",
                nameof(partition));
        }
        return $"{partition}{Separator}{provider:D}";
    }

    /// <summary>The partition <paramref name="scheme"/> says, or null where it isn't a name <see cref="Of"/> makes.</summary>
    public static string? PartitionOf(string scheme) => Read(scheme)?.Partition;

    /// <summary>The provider row's id <paramref name="scheme"/> says, or null where it isn't a name <see cref="Of"/> makes.</summary>
    public static Guid? ProviderOf(string scheme) => Read(scheme)?.Provider;

    private static (string Partition, Guid Provider)? Read(string? scheme)
    {
        if (scheme is null || scheme.Length < Provider + 2 || scheme[^(Provider + 1)] != Separator)
        {
            return null;
        }
        var partition = scheme[..^(Provider + 1)];
        var id = scheme[^Provider..];
        // Exactly as Of writes it, so one row has one name.
        return PartitionShape().IsMatch(partition) && Guid.TryParseExact(id, "D", out var provider) && provider.ToString("D") == id
            ? (partition, provider)
            : null;
    }
}
