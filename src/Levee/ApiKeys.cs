using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The API keys issued in the operation's scope: Levee's one table, each key bound to the full scope key it was issued in
/// (mode and all), limited to the access words it was issued, its secret kept as a SHA-256 hash and answered once. Issued and
/// revoked in the scope's own write, so they're held to the access policy like any write; resolved by the scheme the Host reads
/// them with (<c>o.ApiKeys()</c> in <c>AddLeveeHost</c>) into the app's <c>[SignedIn(Caller.Client)]</c> principal.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key, an OAuth client)",
    Shape = "IApiKeys in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words, expiresAt) answers the key once, [property: Secret]; RevokeAsync(id), ListAsync(), never [Cached]. Its caller: a [SignedIn(Caller.Client)] record, an IAccessLimitedPrincipal. A source's or an agent's own key: IssueForAsync(operation.Id, \"<your-holder>:<id>\", access words, expiresAt) in a Holders = Holders.Any write, its caller the record taking string Holder, an IHeldPrincipal, its operations taking it from context.Scope.Holder. The platform names the target from its own write: IssueAsync(CredentialTarget.Scope(\"<scopeKey>\") or CredentialTarget.HolderIn(\"<scopeKey>\", \"<your-holder>:<id>\"), operation.Id, access words, expiresAt).",
    Index = "`IApiKeys` in the scope's write",
    Doc = "docs/sign-in.md#API keys")]
[ProvidedByModule("Levee.ApiAccess")]
public interface IApiKeys
{
    /// <summary>
    /// Issues a key in the operation's scope, limited to <paramref name="access"/> (operations' access words), its id
    /// <paramref name="id"/>, so a repeat of the write conflicts rather than issuing a second key. From a scope's write. Refused
    /// with <see cref="LeveeErrors.AccessUnknown"/> for a word no operation declares and <see cref="LeveeErrors.AccessBeyondIssuer"/>
    /// for one its caller doesn't hold (a member, by what its roles here grant; a key or a client, by its own access). A caller Levee knows
    /// no limit of (the platform's own, an operator) issues what the policy let it issue.
    /// </summary>
    Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct);

    /// <summary>
    /// Issues a key for <paramref name="holder"/> (a source, an agent: <c>agent:42</c>, opaque to Levee), whose caller is then that
    /// holder in the operation's scope (<see cref="IHeldPrincipal"/>), as <see cref="IssueAsync(Guid, IReadOnlyCollection{string}, DateTimeOffset?, CancellationToken)"/> issues and limits one otherwise.
    /// Only an operation reaching every holder (<see cref="Holders.Any"/>) or a call holding <paramref name="holder"/> itself issues
    /// one, any other refused with <see cref="LeveeErrors.HolderElsewhere"/>.
    /// </summary>
    Task<Result<IssuedApiKey>> IssueForAsync(Guid id, string holder, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct);

    /// <summary>
    /// Revokes the scope's key <paramref name="id"/> at once: false when the scope has no such key unrevoked within the call's reach (a
    /// held call, its own holder's keys; an unheld one, the keys issued for no holder; every holder's, any). From a scope's write.
    /// </summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);

    /// <summary>The scope's keys within the call's reach, as revoking holds it, never their secret or its hash. From an operation in the scope, never a [Cached] one.</summary>
    Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Issues a key at <paramref name="target"/>, a scope key whole or a holder in one, as <see cref="IssueAsync(Guid, IReadOnlyCollection{string}, DateTimeOffset?, CancellationToken)"/>
    /// limits one: from a platform write (<c>Platform = true</c>), the platform's own back office answered the key. A parent is
    /// no key's target (<see cref="LeveeErrors.InvalidInput"/>); a caller bound to a scope key is refused
    /// <see cref="LeveeErrors.AccessBeyondIssuer"/>.
    /// </summary>
    Task<Result<IssuedApiKey>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IApiKeys), "IssueAsync(target, ...)"));

    /// <summary>Revokes the key <paramref name="id"/> at <paramref name="target"/>, exactly: from a platform write. False where there's no such key unrevoked.</summary>
    Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IApiKeys), "RevokeAsync(target, ...)"));

    /// <summary>
    /// The keys at <paramref name="target"/>, exactly (a scope key's own, or one holder's there), never their secret: from a
    /// platform operation, never a [Cached] one.
    /// </summary>
    Task<IReadOnlyList<ApiKey>> ListAsync(CredentialTarget target, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IApiKeys), "ListAsync(target, ...)"));
}

internal static class CredentialTargetChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Unimplemented = new(Area,
        "{0} implements {1} without {2}, which names a credential's target from a platform operation: Levee's own is Levee.ApiAccess'. "
        + "Fix: implement {2} in {0}, or take Levee.ApiAccess' {1} in place of the app's own.");

    public static readonly RunTimeCheck OutsidePlatform = new(Area,
        "{0} asked {1} to {2} at {3}, naming its target, which is the platform's to do, from an operation across every scope (Platform = true){4}. "
        + "Fix: {5}.");
}

/// <summary>Levee.ApiAccess' keys where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedApiKeys(CurrentOperation current) : IApiKeys
{
    public static readonly RunTimeCheck Uncomposed = new("Security",
        "{0} asked {1} to {2}, and the app doesn't compose Levee's API access, which keeps its keys and clients. "
        + "Fix: reference the Levee.ApiAccess package from the project that declares the app's context, <PackageReference Include=\"Levee.ApiAccess\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    private InvalidOperationException Refused(string what) => new(Uncomposed.Format(current.Context?.Descriptor.Name ?? "An operation", nameof(IApiKeys), what));

    public Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) => throw Refused("issue a key");

    public Task<Result<IssuedApiKey>> IssueForAsync(Guid id, string holder, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) =>
        throw Refused("issue a key for a holder");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke a key");

    public Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken ct) => throw Refused("list keys");

    public Task<Result<IssuedApiKey>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) =>
        throw Refused("issue a key at a target");

    public Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct) => throw Refused("revoke a key at a target");

    public Task<IReadOnlyList<ApiKey>> ListAsync(CredentialTarget target, CancellationToken ct) => throw Refused("list keys at a target");
}

/// <summary>A key as it's issued: <see cref="Key"/> is answered this once, and kept nowhere but its hash.</summary>
/// <param name="Id">The key's id, the one the issuing write gave.</param>
/// <param name="Prefix">Its public id, what the audit names a caller with it by.</param>
/// <param name="Key">The key itself, the caller's to keep.</param>
public sealed record IssuedApiKey(Guid Id, string Prefix, [property: Secret] string Key);

/// <summary>A key of the scope, as listed: never its secret.</summary>
public sealed record ApiKey(Guid Id, string Prefix, IReadOnlyList<string> Access, string IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt)
{
    /// <summary>The holder it was issued for (<see cref="IApiKeys.IssueForAsync"/>); null for a key of the scope's own.</summary>
    public string? Holder { get; init; }
}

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
internal sealed record StoredApiKey(Guid Id, byte[] Hash, string ScopeKey, string[] Access, DateTimeOffset? LastUsedAt, string? Holder = null);

/// <summary>Levee's own read of a presented key, and its hourly record of use: the store's, in Levee's key unit.</summary>
internal interface IApiKeyStore
{
    Task<StoredApiKey?> ResolveAsync(string lead, string prefix, CancellationToken ct);

    Task TouchAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// A bearer scheme beside the Host's default one (Levee.Identity's): a request whose <c>Authorization</c> header it
/// <paramref name="Takes"/> is authenticated by it, any other bearer token by the identity provider's validation. Registered by
/// the scheme's own activation (<c>o.ApiKeys()</c> in <c>AddLeveeHost</c>), so the default scheme names none.
/// </summary>
internal sealed record BearerScheme(string Scheme, Func<IServiceProvider, IReadOnlyList<string?>, bool> Takes)
{
    /// <summary>Adds <paramref name="scheme"/> once, however often its activation runs.</summary>
    public static void Add(IServiceCollection services, BearerScheme scheme)
    {
        if (!services.Any(d => d.ImplementationInstance is BearerScheme added && added.Scheme == scheme.Scheme))
        {
            services.AddSingleton(scheme);
        }
    }
}

/// <summary>
/// Whether the request a projection without HTTP of its own (MCP) answers presented a credential the Host refused: no one,
/// answered 401, never anonymous. Levee.AspNetCore's, registered with the key scheme.
/// </summary>
internal interface IRequestCredential
{
    /// <summary>
    /// The selection of the HTTP request a message came on, which the projection's delegate maps; null where it came on none
    /// of this Host's (stdio, in-process: <paramref name="carriesUser"/> false), mapped as it always has.
    /// </summary>
    Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser);
}

/// <summary>
/// A credential the request authenticated with (a key, a registered client's token) that a long-lived response (a stream) asks
/// again whether it still holds: a feature of the request, set by the scheme that read it.
/// </summary>
internal interface IRecheckedCredential
{
    Task<CredentialHold> HoldsAsync(CancellationToken ct);
}

/// <summary>Whether a credential a stream opened with still holds, as its recheck reads it.</summary>
internal enum CredentialHold
{
    Holds,

    /// <summary>Its own lifetime ran out and nothing else: what issued it may issue another, so its caller opens the stream again.</summary>
    Expired,

    /// <summary>Revoked, or what it was issued under ended; a key past its expiry too, which nothing refreshes.</summary>
    Gone,
}

