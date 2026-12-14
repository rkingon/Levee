using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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

/// <summary>A billed send a kept read's fill made, kept with its result: what a call that result answers saved.</summary>
internal sealed record SavedSend(
    [property: System.Text.Json.Serialization.JsonPropertyName("id")] Guid Id,
    [property: System.Text.Json.Serialization.JsonPropertyName("provider")] string Provider,
    [property: System.Text.Json.Serialization.JsonPropertyName("action")] string Action);

/// <summary>What's kept under a read's key: its result as the wire wrote it, and the billed sends its fill made.</summary>
internal sealed record KeptRead(
    [property: System.Text.Json.Serialization.JsonPropertyName("result")] JsonElement Result,
    [property: System.Text.Json.Serialization.JsonPropertyName("saved")] IReadOnlyList<SavedSend> Saved)
{
    public string Write() => JsonSerializer.Serialize(this);

    /// <summary>What <paramref name="kept"/> holds; thrown as unreadable where it isn't this shape.</summary>
    public static KeptRead Read(string kept) =>
        JsonSerializer.Deserialize<KeptRead>(kept) is { Result.ValueKind: not JsonValueKind.Undefined, Saved: not null } read
            ? read
            : throw new JsonException("What's kept isn't a result and the sends it saved.");
}

/// <summary>A <see cref="CachedAttribute"/> read's key, and whether its result may leave the process.</summary>
internal static class ReadCacheKeys
{
    // What a key's value is written as: moved with its shape, so no store answers one release's with another's.
    private const string Format = "2";

    // A result kept under a build's handler and contracts is a build's: another build's is another key.
    private static readonly ConcurrentDictionary<OperationDescriptor, string> Builds = new();

    private static readonly ConcurrentDictionary<Type, bool> Personal = new();

    /// <summary>
    /// The app's own assemblies the process runs, by what each was built as: those the entry assembly references, at any depth,
    /// that carry a role. An adapter rebuilt answers differently from the same handler, so it's another build too.
    /// </summary>
    private static readonly Lazy<string> App = new(() =>
    {
        var built = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Assembly>();
        if (Assembly.GetEntryAssembly() is { } entry)
        {
            pending.Push(entry);
        }
        while (pending.TryPop(out var assembly))
        {
            if (!seen.Add(assembly.FullName ?? ""))
            {
                continue;
            }
            if (assembly.IsDefined(typeof(LeveeRoleAttribute), inherit: false) || assembly == Assembly.GetEntryAssembly())
            {
                built.Add(assembly.ManifestModule.ModuleVersionId.ToString("N"));
            }
            foreach (var name in assembly.GetReferencedAssemblies())
            {
                try
                {
                    pending.Push(Assembly.Load(name));
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    // One the process can't load is one it never runs.
                }
            }
        }
        return string.Join(",", built);
    });

    /// <summary>
    /// The key of <paramref name="operation"/>'s result: its name and input as written canonically, the build that answers it
    /// (the app's assemblies, its handler's and its contracts'), the app's version, the scope and its holder (a shared read's too:
    /// a held call reads its holder's rows), the database and generation it's
    /// read at (none for one kept <see cref="CachedAttribute.AcrossScopes"/>, kept its seconds whatever commits), and the
    /// caller unless the read is <see cref="CachedAttribute.Shared"/>, as the whole principal, since two credentials of one
    /// subject may be answered differently. Hashed, so no input or subject is in the store's keys. Null where the caller can't
    /// be written, so its result isn't told from another's.
    /// </summary>
    public static string? Of(OperationDescriptor descriptor, CachedAttribute cached, IOperation operation, WorkScope scope, Principal principal,
        ReadGeneration generation, Func<Type> handler, string? appVersion)
    {
        string caller;
        try
        {
            caller = (cached.Shared ? "" : $"{principal.GetType().FullName}:{JsonSerializer.Serialize(principal, principal.GetType())}"
                    // What its credential limits it to, however it's kept (a job's from its enqueuer), in one order.
                    + (CredentialLimits.Of(principal) is { } limit ? $":{JsonSerializer.Serialize(limit.Order(StringComparer.Ordinal))}" : ""))
                // Where a delivery holds it, a shared read's too: what an unbound caller's read reached (a nested read in no one's
                // scope) isn't answered to one its binding would refuse it.
                + (Dispatcher.DeliveryBinding(principal) is { } bound
                    ? $":{JsonSerializer.Serialize(bound.Holder is { } holder
                        ? new[] { bound.Scope, bound.Parent, bound.Partition, bound.Handed ? bound.HandedTo : null, holder }
                        : new[] { bound.Scope, bound.Parent, bound.Partition, bound.Handed ? bound.HandedTo : null })}"
                    : "")
                // And where a process holds it, narrower than its delivery's binding may be (one scope of a partition).
                + (Dispatcher.ConfinedTo(principal) is { } confined ? $":confined:{JsonSerializer.Serialize(new[] { confined.Key, confined.Parent, confined.Unscoped ? "unscoped" : "", confined.Holder })}" : "");
        }
        catch (Exception e) when (e is NotSupportedException or JsonException or InvalidOperationException)
        {
            return null;
        }
        var build = Builds.GetOrAdd(descriptor, d => string.Join(",", new[] { d.InputType, d.ResultType, handler() }
            .Select(t => t.Assembly.ManifestModule.ModuleVersionId.ToString("N")).Distinct().Order(StringComparer.Ordinal)));
        var input = Convert.ToHexString(Dispatcher.StepHash(scope, operation, descriptor.InputType));
        // As a JSON array, so no part's text can run into the next's.
        var parts = JsonSerializer.Serialize(new[] { Format, generation.Target, cached.AcrossScopes ? "" : generation.Generation, App.Value, build,
            appVersion ?? "", scope.Key ?? "", scope.Unscoped ? "unscoped" : "scoped", scope.Holder ?? "", scope.EveryHolder ? "every holder" : "", caller, input });
        return $"levee:read:{descriptor.Name}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts)))}";
    }

    /// <summary>
    /// Whether what <paramref name="sent"/> reads is under the generation a read in <paramref name="sender"/>'s scope is kept
    /// under, and the holder its key names: its own partition's, holding as it holds, or what every scope shares, which every key
    /// holds. Never every scope's.
    /// </summary>
    public static bool Covers(WorkScope sender, WorkScope sent) =>
        !sent.Platform && sent.Parent is null && sent.Holder == sender.Holder && sent.EveryHolder == sender.EveryHolder
        && (sent.Unscoped || (sent.Key is not null && sent.Partition == sender.Partition));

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
