using System.Security.Cryptography;

namespace Levee;

/// <summary>
/// The OAuth clients registered in the operation's scope: Levee's one table, each bound to the full scope key it was issued in
/// (mode and all), limited to the access words it was issued, its secret kept as a SHA-256 hash and answered once. Issued and
/// revoked in the scope's own write; the Host's identity provider takes a client's token request against its row, and every
/// token it was issued against it as it's used, so a client revoked stops at once.
/// </summary>
[Brief("A tenant's server that takes OAuth tokens, registered by the tenant (a client issued and revoked in its scope)",
    Shape = "IRegisteredClients in a scope's write (Effects.Write, Idempotency.Conflicts): IssueAsync(operation.Id, access words) answers the client id and its secret once, as the contract's result, the secret [property: Secret]; RevokeAsync(id) from a scope's write, ListAsync() from its read, never [Cached]. Its token, from connect/token by client credentials, is a [SignedIn(Caller.Client)] record's, as an API key's is.",
    Index = "`IRegisteredClients` in the scope's write",
    Doc = "docs/sign-in.md#Registered clients")]
public interface IRegisteredClients
{
    /// <summary>
    /// Registers a client in the operation's scope, limited to <paramref name="access"/> (operations' access words), its id
    /// <paramref name="id"/>, so a repeat of the write conflicts rather than registering a second. From a scope's write. Refused
    /// with <see cref="LeveeErrors.AccessUnknown"/> for a word no operation declares and <see cref="LeveeErrors.AccessBeyondIssuer"/>
    /// for one its caller doesn't hold, as <see cref="IApiKeys.IssueAsync"/> is. The client is pending until its first token.
    /// </summary>
    Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct);

    /// <summary>
    /// Revokes the scope's client <paramref name="id"/> at once: no token is issued to it again, and none it holds is honored
    /// again. False when the scope has no such client unrevoked. From a scope's write.
    /// </summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);

    /// <summary>The scope's clients, never their secret or its hash. From an operation in the scope, never a [Cached] one.</summary>
    Task<IReadOnlyList<RegisteredClient>> ListAsync(CancellationToken ct);
}

/// <summary>A client as it's issued: <see cref="Secret"/> is answered this once, and kept nowhere but its hash.</summary>
/// <param name="Id">The client's id, the one the issuing write gave.</param>
/// <param name="ClientId">Its OAuth <c>client_id</c>, what it asks for a token with and the audit names it by.</param>
/// <param name="Secret">Its <c>client_secret</c>, the caller's to hand to the server it's for.</param>
public sealed record IssuedClient(Guid Id, string ClientId, [property: Secret] string Secret);

/// <summary>
/// A client of the scope, as listed: never its secret. <see cref="ActivatedAt"/> is its first token request that was authenticated,
/// admitted and recorded; null while it's pending.
/// </summary>
public sealed record RegisteredClient(Guid Id, string ClientId, IReadOnlyList<string> Access, string IssuedBy, DateTimeOffset IssuedAt,
    DateTimeOffset? ActivatedAt, DateTimeOffset? RevokedAt)
{
    /// <summary>Pending until its first token, active from then, revoked once it is.</summary>
    public RegisteredClientState State => RevokedAt is not null ? RegisteredClientState.Revoked
        : ActivatedAt is null ? RegisteredClientState.Pending
        : RegisteredClientState.Active;
}

/// <summary>Where a registered client is in its life.</summary>
public enum RegisteredClientState
{
    /// <summary>Issued, and no token taken with it yet.</summary>
    Pending,

    /// <summary>It has taken a token with its secret.</summary>
    Active,

    /// <summary>Revoked: no token is issued to it, and none it holds is honored.</summary>
    Revoked,
}

/// <summary>A client as Levee's clients unit reads it: only a live one (unrevoked) is found.</summary>
internal sealed record StoredClient(Guid Id, byte[] Hash, string ScopeKey, string[] Access);

/// <summary>Levee's own reads of a registered client and its activation: the store's, in Levee's clients unit.</summary>
internal interface IRegisteredClientStore
{
    /// <summary>The live client <paramref name="clientId"/>, read-only.</summary>
    Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct);

    /// <summary>Whether the client registered as <paramref name="id"/> is still live: what a token issued to it is held to.</summary>
    Task<bool> LiveAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// The live client <paramref name="clientId"/>, recorded active as its token is issued: the row a token binds, locked until
    /// the unit commits, so a revocation either came first and nothing is found, or waits and stops the token where it's used.
    /// </summary>
    Task<StoredClient?> ActivateAsync(string clientId, CancellationToken ct);
}

/// <summary>A registered client's id and secret: <c>lvs_</c> and a public id; 256 random bits, of which only a SHA-256 hash is kept.</summary>
internal static class ClientText
{
    public const string Lead = "lvs_";

    /// <summary>The system subject whose platform unit alone reads and activates a registered client.</summary>
    public const string Resolver = "levee.clients";

    private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create(Alphabet);

    public static (string ClientId, string Secret, byte[] Hash) Make()
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (Lead + RandomNumberGenerator.GetString(Alphabet, ApiKeyText.PrefixLength), secret, ApiKeyText.Hash(secret));
    }

    /// <summary>Whether <paramref name="clientId"/> is shaped as one Levee registers: only such an id is read against the table.</summary>
    public static bool Shaped(string? clientId) =>
        clientId is { Length: var length } && length == Lead.Length + ApiKeyText.PrefixLength && clientId.StartsWith(Lead, StringComparison.Ordinal)
        && clientId.AsSpan(Lead.Length).IndexOfAnyExcept(Letters) < 0;
}
