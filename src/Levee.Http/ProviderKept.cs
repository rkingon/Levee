using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Http;

/// <summary>
/// What a kept action's read answered, and how long Levee keeps it (<see cref="ProviderReply.KeepFor{T}(T, TimeSpan)"/>,
/// <see cref="ProviderKeeping.KeepFor{T}(Result{T}, TimeSpan)"/>): the reply decides, since a vendor may say "not found" inside
/// a 200. A failure, or an answer read without <c>KeepFor</c>, is answered and never kept.
/// </summary>
public readonly struct Kept<T>
{
    internal Kept(Result<T> result, TimeSpan? time)
    {
        Result = result;
        Time = time;
    }

    /// <summary>What the call answers.</summary>
    public Result<T> Result { get; }

    /// <summary>How long it's kept from now; null where it isn't.</summary>
    internal TimeSpan? Time { get; }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2225", Justification = "KeepFor is the named way to keep; this is a read's answer kept for no time.")]
    public static implicit operator Kept<T>(Result<T> result) => new(result, null);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2225", Justification = "KeepFor is the named way to keep; this is a read's refusal, never kept.")]
    public static implicit operator Kept<T>(Error error) => new(error, null);
}

/// <summary>How a kept action's read keeps what it read: <c>reply.Read&lt;T&gt;().KeepFor(TimeSpan.FromDays(14))</c>.</summary>
public static class ProviderKeeping
{
    /// <summary>
    /// <paramref name="result"/>, kept for <paramref name="time"/> where it's a success: asked again within it, the action sends
    /// nothing. Only in a read of an action marked <c>Keeps = true</c> (LEVEE291).
    /// </summary>
    public static Kept<T> KeepFor<T>(this Result<T> result, TimeSpan time) => new(result, KeptTime.Held(time));
}

internal static class KeptTime
{
    public static TimeSpan Held(TimeSpan time) =>
        time > TimeSpan.Zero ? time : throw new ArgumentOutOfRangeException(nameof(time), time, "A kept answer is kept for a time longer than none.");
}

/// <summary>How a kept action keeps its answers, as its <see cref="ProviderActionAttribute"/> declares.</summary>
/// <param name="AcrossScopes">One answer for every scope sending with the same credential row (<see cref="ProviderActionAttribute.KeepsAcrossScopes"/>).</param>
/// <param name="Version">What moves every key of the action (<see cref="ProviderActionAttribute.KeepsVersion"/>).</param>
internal sealed record KeptAction(bool AcrossScopes, int Version);

internal static class KeptChecks
{
    private const string Area = "Vendor calls";

    public static readonly StartupCheck KeptChange = new(Area,
        "{0}.{1} keeps its answer (Keeps = true) and acts as Acts.{2}: only a read's answer is the same when it's asked again (LEVEE290). "
        + "Fix: take Keeps = true off, or declare the action Acts.Reads where it changes nothing at the vendor.");

    public static readonly StartupCheck KeptUndeclared = new(Area,
        "{0}.{1} sets {2} without Keeps = true, which says how a kept answer is kept (LEVEE290). Fix: add Keeps = true, or take {2} off.");

    public static readonly StartupCheck KeptWhoConsented = new(Area,
        "{0}.{1} reads who consented (ReadsWhoConsented = true) and keeps its answer: a consent's reads are sent once, before the app decides on it. "
        + "Fix: take Keeps = true off.");

    public static readonly StartupCheck KeptUnsealed = new(Area,
        "{0} keeps vendors' answers ({1}), and {2}: every kept answer is sealed in the store, so the app doesn't start. Fix: register the key ring every node "
        + "shares, persisted and protected at rest, under one application name: services.AddDataProtection().SetApplicationName(\"<your-app>\")"
        + ".PersistKeysTo...(...).ProtectKeysWith...(...).");

    public static readonly StartupCheck KeptBehindHandler = new(Area,
        "{0} keeps vendors' answers ({1}), and its client has a handler of the app's, {2}, which could answer, rewrite or re-aim a send whose answer is kept "
        + "for the vendor's. Fix: take the handler off {0}'s registration; what it did (a header, a version) goes in the action's request (WithHeader).");

    public static readonly RunTimeCheck KeptUnkeyable = new(Area,
        "{0} {1} keeps its answer, and is sent with {2}: a kept answer stands for an account Levee names without its secret. "
        + "Fix: {3}.");

    public static readonly RunTimeCheck KeptByAnotherOverload = new(Area,
        "{0} {1} keeps its answer, and {2}. Fix: send it with a read that keeps: {3}.");

    public static readonly RunTimeCheck KeptReadCaptures = new(Area,
        "{0} {1} keeps its answer, and its read captures {2}: an answer kept from one call's read is every later call's, so what the read made of one caller "
        + "would be answered to the next (LEVEE291). Fix: make the read static (static reply => reply.Status switch {{ ... }}), and map what's the caller's after SendAsync.");

    public static readonly RunTimeCheck KeptOpenBody = new(Area,
        "{0} {1} keeps its answer, and its body, {2}, is {3}: whether it holds a secret, which its key would be made of, can't be told from its type (LEVEE292). "
        + "Fix: send a vendor's record whose every member is a sealed record or a value, or take Keeps = true off.");

    public static readonly RunTimeCheck KeptSecretBody = new(Area,
        "{0} {1} keeps its answer, and its body, {2}, holds a secret at {3}: its key would be made of it (LEVEE292). "
        + "Fix: send a secret only as the action's credential (WithCredential), or take Keeps = true off.");

    public static readonly RunTimeCheck KeptKeepForUnkept = new(Area,
        "{0} {1} reads its answer with KeepFor, and isn't marked to keep it (LEVEE291). Fix: [ProviderAction(\"{1}\", Acts.Reads, Keeps = true)], or answer without KeepFor.");

    public static readonly RunTimeCheck KeptUnstored = new(Area,
        "{0} {1} keeps its answer, and nothing registered here keeps it: {2}. "
        + "Fix: compose the app with its store, AddLeveePostgres<YourDbContext>(...); in a test of an adapter alone, register its wire, services.AddLeveeVendorWire(\"{0}\").");

    public static readonly RunTimeCheck ForgetFromRead = new(Area,
        "{0} forgets {1}'s kept answers from a read: a forget is a write, committed with the operation's. Fix: forget from the handler of an operation that writes.");

    public static readonly RunTimeCheck ForgetUnreached = new(Area,
        "{0} forgets {1}'s kept answers shared across scopes, {2}, and its operation reaches only its own scope's. Fix: {3}.");
}

/// <summary>
/// The key ring a Host with a kept action needs, as it starts: registered, and sealing what it opens, so the first answer kept
/// isn't the first to find it missing. Every kept answer is sealed in the store, whatever it holds.
/// </summary>
internal sealed class KeptAtStart : ILeveeStartCheck
{
    public static readonly KeptAtStart Instance = new();

    private static readonly byte[] Probe = "levee:kept-at-start"u8.ToArray();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var kept = services.GetServices<KeptActions>().ToList();
        if (kept.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        var providers = string.Join(", ", kept.Select(k => k.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var actions = string.Join(", ", kept.SelectMany(k => k.Actions.Select(a => $"{k.Provider} {a}")).Order(StringComparer.Ordinal));
        if (services.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>() is not { } protection)
        {
            return Task.FromResult<IReadOnlyList<string>>([KeptChecks.KeptUnsealed.Format(providers, actions, "no Data Protection key ring is registered to seal them")]);
        }
        try
        {
            var protector = protection.CreateProtector("Levee.KeptAnswer.v1", "levee:start");
            if (!protector.Unprotect(protector.Protect(Probe)).AsSpan().SequenceEqual(Probe))
            {
                return Task.FromResult<IReadOnlyList<string>>([KeptChecks.KeptUnsealed.Format(providers, actions, "the key ring opens what it seals as something else")]);
            }
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            return Task.FromResult<IReadOnlyList<string>>([KeptChecks.KeptUnsealed.Format(providers, actions, $"the key ring doesn't open what it seals: {e.Message}")]);
        }
        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}
