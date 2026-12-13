using System.Collections.Frozen;
using System.Security.Cryptography;

namespace Levee;

/// <summary>
/// The API keys issued in the operation's scope: Levee's one table, each key bound to the full scope key it was issued in
/// (mode and all), limited to the access words it was issued, its secret kept as a SHA-256 hash and answered once. Issued and
/// revoked in the scope's own write, so they're held to the access policy like any write; resolved by the Host's
/// <c>AddLeveeApiKeys</c> scheme into the app's <c>[SignedIn(Caller.Client)]</c> principal.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key, an OAuth client)",
    Shape = "IApiKeys in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, [property: Secret]; RevokeAsync(id), ListAsync(), never [Cached]. Its caller: a [SignedIn(Caller.Client)] record, an IAccessLimitedPrincipal.",
    Index = "`IApiKeys` in the scope's write",
    Doc = "docs/sign-in.md#API keys")]
public interface IApiKeys
{
    /// <summary>
    /// Issues a key in the operation's scope, limited to <paramref name="access"/> (operations' access words), its id
    /// <paramref name="id"/>, so a repeat of the write conflicts rather than issuing a second key. From a scope's write. Refused
    /// with <see cref="LeveeErrors.AccessUnknown"/> for a word no operation declares and <see cref="LeveeErrors.AccessBeyondIssuer"/>
    /// for one its caller doesn't hold (a member, by its role here; a key or a client, by its own access). A caller Levee knows
    /// no limit of (the platform's own, an operator) issues what the policy let it issue.
    /// </summary>
    Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct);

    /// <summary>Revokes the scope's key <paramref name="id"/> at once: false when the scope has no such key unrevoked. From a scope's write.</summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);

    /// <summary>The scope's keys, never their secret or its hash. From an operation in the scope, never a [Cached] one.</summary>
    Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct);
}

/// <summary>A key as it's issued: <see cref="Key"/> is answered this once, and kept nowhere but its hash.</summary>
/// <param name="Id">The key's id, the one the issuing write gave.</param>
/// <param name="Prefix">Its public id, what the audit names a caller with it by.</param>
/// <param name="Key">The key itself, the caller's to keep.</param>
public sealed record IssuedApiKey(Guid Id, string Prefix, [property: Secret] string Key);

/// <summary>A key of the scope, as listed: never its secret.</summary>
public sealed record ApiKey(Guid Id, string Prefix, IReadOnlyList<string> Access, string IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt);

/// <summary>
/// A principal its credential limits to the access words it was issued (an API key, a registered client): the dispatcher
/// refuses an operation whose access isn't among them (<see cref="LeveeErrors.AccessNotGranted"/>), whatever the policy grants,
/// and, when it's an <see cref="IScopedPrincipal"/>, any scope but its own key, whole.
/// </summary>
public interface IAccessLimitedPrincipal
{
    IReadOnlySet<string> Access { get; }
}

/// <summary>
/// What a principal's credential limits it to: its record's access (LEVEE044 holds it to what the token or key carried), or a
/// job's kept from its enqueuer; null when nothing limits it.
/// </summary>
internal static class CredentialLimits
{
    // A job's or a process's run, kept from whoever enqueued it, on the copy it runs as: whatever the app restores it as, it's
    // held to the words and the scope key its enqueuer's credential was.
    private sealed record Held(IReadOnlySet<string> Access, string? Scope);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, Held> Kept = [];

    public static void Keep(Principal principal, IReadOnlySet<string>? access, string? scope)
    {
        if (access is not null)
        {
            Kept.AddOrUpdate(principal, new Held(access.ToFrozenSet(StringComparer.Ordinal), string.IsNullOrWhiteSpace(scope) ? null : scope));
        }
    }

    public static IReadOnlySet<string>? Of(Principal principal)
    {
        IReadOnlySet<string>? limit = principal is IAccessLimitedPrincipal limited ? limited.Access : null;
        if (principal is JobPrincipal { Access: { } carried })
        {
            limit = Intersect(limit, carried);
        }
        return Kept.TryGetValue(principal, out var kept) ? Intersect(limit, kept.Access) : limit;
    }

    /// <summary>The scope keys a limited principal's credential is bound to: its own, and a restored job's kept one.</summary>
    public static IEnumerable<string> BoundTo(Principal principal)
    {
        if (Of(principal) is null)
        {
            yield break;
        }
        if ((principal as IScopedPrincipal)?.ScopeKey is { Length: > 0 } own)
        {
            yield return own;
        }
        if (Kept.TryGetValue(principal, out var kept) && kept.Scope is { Length: > 0 } restored)
        {
            yield return restored;
        }
    }

    /// <summary>
    /// What a caller holds, which what it grants (a key, an invitation) can't exceed: a member's role here, a credential's own
    /// access, both where both are known; null where Levee knows no limit, and the policy's grant of the write is the authority.
    /// </summary>
    public static IReadOnlySet<string>? HeldBy(OperationContext context, OperationCatalog catalog, LeveeOptions options)
    {
        var held = Of(context.Principal);
        if (context.Principal is IMemberPrincipal)
        {
            var role = catalog.All.Select(o => o.Access).Distinct(StringComparer.Ordinal)
                .Where(a => options.Roles.Grants(context.Role, context.ParentRole, a)).ToHashSet(StringComparer.Ordinal);
            held = Intersect(held, role);
        }
        return held;
    }

    /// <summary>
    /// The access words a credential (a key, a client, <paramref name="what"/>) is issued, distinct and in one order: refused when
    /// one is blank or no operation declares it (<see cref="LeveeErrors.AccessUnknown"/>), or its issuer doesn't hold it
    /// (<see cref="LeveeErrors.AccessBeyondIssuer"/>).
    /// </summary>
    public static Result<string[]> Issuable(IReadOnlyCollection<string> access, OperationContext context, OperationCatalog catalog, LeveeOptions options, string what)
    {
        // A wire's array can carry a null its type says it can't.
        if (access.Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(LeveeErrors.AccessUnknown, "An access word is blank.");
        }
        var words = access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var declared = catalog.All.Select(o => o.Access).ToHashSet(StringComparer.Ordinal);
        var unknown = words.FirstOrDefault(w => !declared.Contains(w));
        if (words.Length == 0 || unknown is not null)
        {
            return Error.Validation(LeveeErrors.AccessUnknown, unknown is null ? $"{what} is issued for at least one access word." : $"No operation declares the access '{unknown}'.");
        }
        return HeldBy(context, catalog, options) is { } held && words.FirstOrDefault(w => !held.Contains(w)) is { } beyond
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, $"The caller doesn't hold '{beyond}', so it can't issue {what.ToLowerInvariant()} that does.")
            : words;
    }

    /// <summary>What a job or a process keeps of its caller's limit, in one order; null when nothing limits it.</summary>
    public static string[]? Stored(Principal principal) => Of(principal) is { } limit ? [.. limit.Order(StringComparer.Ordinal)] : null;

    public static IReadOnlySet<string>? Read(string[]? stored) => stored?.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> Intersect(IReadOnlySet<string>? limit, IReadOnlySet<string> other) =>
        limit is null ? other.ToFrozenSet(StringComparer.Ordinal) : limit.Where(other.Contains).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Why a principal its credential limits may not run <paramref name="descriptor"/> in <paramref name="scope"/>; null when it
    /// may, or when nothing limits it.
    /// </summary>
    public static Error? Refuses(OperationDescriptor descriptor, Principal principal, WorkScope scope)
    {
        if (Of(principal) is not { } limit)
        {
            return null;
        }
        if (!limit.Contains(descriptor.Access))
        {
            return Error.Forbidden(LeveeErrors.AccessNotGranted, $"The caller's credential wasn't issued '{descriptor.Access}'.");
        }
        // A member a credential limits acts in the one partition it consented to, never joining another.
        return principal is IMemberPrincipal && descriptor.Joins != Join.None
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{descriptor.Name} runs outside the scope the member consented to.")
            : RefusesScope(descriptor.Name, principal, scope);
    }

    /// <summary>
    /// Why a principal its credential limits may not act in <paramref name="scope"/> at all, whatever it runs
    /// (<paramref name="what"/>); null when it may, or when nothing limits it.
    /// </summary>
    public static Error? RefusesScope(string what, Principal principal, WorkScope scope)
    {
        if (Of(principal) is null)
        {
            return null;
        }
        // A member a credential limits (a delegate, or work restored from one) acts in the one partition the member consented
        // to: never across their others (an unscoped read of their memberships).
        if (principal is IMemberPrincipal && scope.Unscoped)
        {
            return Error.Forbidden(LeveeErrors.ScopeViolation, $"{what} runs outside the scope the member consented to.");
        }
        // A scope's credential is that scope key's, whole: another key, another mode, a parent's level and every scope are refused.
        return !scope.Unscoped && BoundTo(principal).Any(key => scope.Key != key)
            ? Error.Forbidden(LeveeErrors.ScopeViolation, $"{what} runs outside the scope the caller's credential is bound to.")
            : null;
    }
}

/// <summary>A key as Levee's key unit reads it, by its public id: only a live one (unrevoked, unexpired) is found.</summary>
internal sealed record StoredApiKey(Guid Id, byte[] Hash, string ScopeKey, string[] Access, DateTimeOffset? LastUsedAt);

/// <summary>Levee's own read of a presented key, and its hourly record of use: the store's, in Levee's key unit.</summary>
internal interface IApiKeyStore
{
    Task<StoredApiKey?> ResolveAsync(string lead, string prefix, CancellationToken ct);

    Task TouchAsync(Guid id, CancellationToken ct);
}

/// <summary>Registered with the key scheme, so a Host's default scheme (Levee.Identity's) sends a key there only when it is.</summary>
internal sealed class ApiKeysRegistered;

/// <summary>
/// Whether the request a projection without HTTP of its own (MCP) answers presented a credential the Host refused: no one,
/// answered 401, never anonymous. Levee.AspNetCore's, registered with the key scheme.
/// </summary>
internal interface IRequestCredential
{
    Task<bool> RefusedAsync();
}

/// <summary>
/// A credential the request authenticated with (a key, a registered client's token) that a long-lived response (a stream) asks
/// again whether it still holds: a feature of the request, set by the scheme that read it.
/// </summary>
internal interface IRecheckedCredential
{
    Task<bool> HoldsAsync(CancellationToken ct);
}

/// <summary>An API key's text: the app's lead for keys, its public id, then its secret, of which only a SHA-256 hash is kept.</summary>
internal static class ApiKeyText
{
    /// <summary>The scheme a presented key authenticates with.</summary>
    public const string Scheme = "Levee.ApiKeys";

    /// <summary>The system subject whose read-only platform unit alone resolves a presented key.</summary>
    public const string Resolver = "levee.keys";

    /// <summary>The public id's length: 16 of 32 letters and digits, 80 bits, never reused.</summary>
    public const int PrefixLength = 16;

    /// <summary>A public id's letters: no 0, 1, l or o, so one read aloud or copied by hand stays one.</summary>
    public const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    public static (string Prefix, string Key, byte[] Hash) Make(string lead)
    {
        var prefix = RandomNumberGenerator.GetString(Alphabet, PrefixLength);
        var secret = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (prefix, $"{lead}{prefix}_{secret}", Hash(secret));
    }

    public static byte[] Hash(string secret) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));

    /// <summary>The key an <c>Authorization</c> header (sent once) presents as a bearer token, when it's shaped as one.</summary>
    public static bool Bearer(IReadOnlyList<string?> authorization, CredentialLead? leads, out string lead, out string prefix, out string secret)
    {
        lead = prefix = secret = "";
        return authorization is [{ } header] && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && TryRead(header["Bearer ".Length..].Trim(), leads, out lead, out prefix, out secret);
    }

    /// <summary>
    /// Whether <paramref name="text"/> is shaped as a key under one of <paramref name="leads"/>, current or retired (it may still be
    /// no one's), and its parts. A key is its row, found by its public id and the lead it was issued under, both.
    /// </summary>
    public static bool TryRead(string text, CredentialLead? leads, out string lead, out string prefix, out string secret)
    {
        lead = prefix = secret = "";
        if (leads?.Of(text) is not { } read || text.Length <= read.Length + PrefixLength + 1 || text[read.Length + PrefixLength] != '_')
        {
            return false;
        }
        lead = read;
        prefix = text.Substring(lead.Length, PrefixLength);
        secret = text[(lead.Length + PrefixLength + 1)..];
        return prefix.All(Alphabet.Contains) && secret.Length is > 0 and <= 128;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
