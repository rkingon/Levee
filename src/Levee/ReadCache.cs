using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Levee;

/// <summary>
/// Where a <see cref="CachedAttribute"/> read's results are kept, as the wire wrote them: the store a unit of work's package
/// registers (Postgres's, over HybridCache). A failure to reach it is logged by the store and answered as a miss, never the read's failure.
/// </summary>
internal interface IReadCache
{
    /// <summary>The result kept under <paramref name="key"/>, as the wire wrote it, or null.</summary>
    ValueTask<string?> GetAsync(string key, CancellationToken ct);

    /// <summary>
    /// Keeps <paramref name="result"/> under <paramref name="key"/> for <paramref name="expiry"/> at most; <paramref name="local"/>,
    /// in this process alone, never the distributed store: a result holding personal data.
    /// </summary>
    ValueTask SetAsync(string key, string result, TimeSpan expiry, bool local, CancellationToken ct);
}

/// <summary>
/// What a read's result is kept under, as the transaction it's read in sees the database: where it resolves names, and the
/// generation of the scope's partition and of what every scope shares, each a write's commit moves.
/// </summary>
/// <param name="Target">The server, database, role and search path the transaction reads.</param>
/// <param name="Generation">The partition's generation and the shared one, read before anything else in the transaction.</param>
internal sealed record ReadGeneration(string Target, string Generation);

/// <summary>A <see cref="CachedAttribute"/> read's key, and whether its result may leave the process.</summary>
internal static class ReadCacheKeys
{
    // A result kept under a build's handler and contracts is a build's: another build's is another key.
    private static readonly ConcurrentDictionary<OperationDescriptor, string> Builds = new();

    private static readonly ConcurrentDictionary<Type, bool> Personal = new();

    /// <summary>
    /// The key of <paramref name="operation"/>'s result: its name and input as written canonically, the build that answers it
    /// (its handler's assembly and its contracts'), the app's version, the scope, the database and generation it's read at, and
    /// the caller unless the read is <see cref="CachedAttribute.Shared"/>. Hashed, so no input or subject is in the store's keys.
    /// </summary>
    public static string Of(OperationDescriptor descriptor, CachedAttribute cached, IOperation operation, WorkScope scope, Principal principal,
        ReadGeneration generation, Func<Type> handler, string? appVersion)
    {
        var build = Builds.GetOrAdd(descriptor, d => string.Join(",", new[] { d.InputType, d.ResultType, handler() }
            .Select(t => t.Assembly.ManifestModule.ModuleVersionId.ToString("N")).Distinct().Order(StringComparer.Ordinal)));
        var input = Convert.ToHexString(Dispatcher.StepHash(scope, operation, descriptor.InputType));
        // As a JSON array, so no part's text can run into the next's.
        var parts = System.Text.Json.JsonSerializer.Serialize(new[] { generation.Target, generation.Generation, build, appVersion ?? "", scope.Key ?? "",
            scope.Unscoped ? "unscoped" : "scoped", cached.Shared ? "" : principal.Subject, input });
        return $"levee:read:{descriptor.Name}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts)))}";
    }

    /// <summary>
    /// Whether a result of <paramref name="type"/> holds personal data, kept then in this process alone: a read answers no
    /// secret (the catalog refuses one), so what's marked is personal.
    /// </summary>
    public static bool HoldsPersonal(Type type) => Personal.GetOrAdd(type, t => LeveeJson.FindMarked(t, LeveeJson.Options) is not null);
}

internal static class ReadCacheChecks
{
    private const string Area = "Caching";

    public static readonly StartupCheck Uncacheable = new(Area,
        "{0} is [Cached], but {1}. Fix: {2}");
}
