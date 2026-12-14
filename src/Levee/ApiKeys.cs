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


/// <summary>A key as Levee's key unit reads it, by its public id: only a live one (unrevoked, unexpired) is found.</summary>
internal sealed record StoredApiKey(Guid Id, byte[] Hash, string ScopeKey, string[] Access, DateTimeOffset? LastUsedAt);

/// <summary>Levee's own read of a presented key, and its hourly record of use: the store's, in Levee's key unit.</summary>
internal interface IApiKeyStore
{
    Task<StoredApiKey?> ResolveAsync(string lead, string prefix, CancellationToken ct);

    Task TouchAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// A bearer scheme beside the Host's default one (Levee.Identity's): a request whose <c>Authorization</c> header it
/// <paramref name="Takes"/> is authenticated by it, any other bearer token by the identity provider's validation. Registered by
/// the scheme's own activation (<c>AddLeveeApiKeys</c>), so the default scheme names none.
/// </summary>
internal sealed record BearerScheme(string Scheme, Func<IServiceProvider, IReadOnlyList<string?>, bool> Takes)
{
    /// <summary>Adds <paramref name="scheme"/> once, however often its activation runs.</summary>
    public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services, BearerScheme scheme)
    {
        if (!services.Any(d => d.ImplementationInstance is BearerScheme added && added.Scheme == scheme.Scheme))
        {
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, scheme);
        }
    }
}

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

