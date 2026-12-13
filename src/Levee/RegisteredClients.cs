using System.Security.Cryptography;

namespace Levee;

/// <summary>
/// The OAuth clients registered in the operation's scope, or at the parent's level a member's write runs at: Levee's one table,
/// each bound to the full scope key it was issued in (mode and all) or to that parent, limited to the access words it was
/// issued, its secret kept as a SHA-256 hash and answered once. Issued and revoked in that write; the Host's identity provider
/// takes a client's token request against its row, and every token it was issued against it as it's used, so a client revoked
/// stops at once.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key, an OAuth client)",
    Shape = "As IApiKeys, in a scope's write: IssueAsync(operation.Id, access words) answers a client id and its secret once.",
    Index = "`IRegisteredClients`",
    Doc = "docs/sign-in.md#Registered clients")]
[Brief("A client's token narrowed to some of its access words (a read-only token)",
    Shape = "The client asks connect/token for scope=<word> <word>, of the words IRegisteredClients.IssueAsync gave it: the token carries those alone, and a word it wasn't issued is refused. No second client per word.",
    Index = "`scope=` at `connect/token`",
    Doc = "docs/sign-in.md#A token narrowed to some of its words")]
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
    /// As <see cref="IssueAsync"/>, but the client is let in only once <see cref="HandOverAsync"/> records its secret delivered
    /// (to a vault, a secrets manager): until then its token requests are refused, its secret right or not.
    /// </summary>
    Task<Result<IssuedClient>> IssueForHandOverAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct);

    /// <summary>
    /// Lets in the client <paramref name="id"/>, issued by <see cref="IssueForHandOverAsync"/>, now that its secret is where its
    /// server reads it. False when there's no such client awaiting its hand-over here (let in already, revoked, or another's).
    /// From the write it was issued in's scope or parent.
    /// </summary>
    Task<bool> HandOverAsync(Guid id, CancellationToken ct);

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
    /// <summary>
    /// When it was let in: as it was issued, or by its hand-over write (<see cref="IRegisteredClients.HandOverAsync"/>); null while
    /// it awaits that. Distinct from <see cref="ActivatedAt"/>, its first token.
    /// </summary>
    public DateTimeOffset? HandedOverAt { get; init; } = IssuedAt;

    /// <summary>Awaiting its hand-over, if it was issued for one; pending until its first token; active from then; revoked once it is.</summary>
    public RegisteredClientState State => RevokedAt is not null ? RegisteredClientState.Revoked
        : ActivatedAt is not null ? RegisteredClientState.Active
        : HandedOverAt is null ? RegisteredClientState.AwaitingHandOver
        : RegisteredClientState.Pending;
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

    /// <summary>Issued for a hand-over that hasn't been written yet: no token is issued to it.</summary>
    AwaitingHandOver,
}

/// <summary>
/// Who Levee asks a parent's client's admission as (Levee.Identity's <c>AdmitsParentClients</c>): held to that client's parent,
/// so it reads at that parent's level and nowhere else, as any caller held to a parent does. Made by Levee alone, so the access
/// policy grants it by its type; recorded as the system acting.
/// </summary>
public sealed record ParentClientAdmitter : Principal, IParentScopedPrincipal
{
    internal ParentClientAdmitter(string parent)
        : base("levee.identity")
    {
        Parent = parent;
    }

    /// <summary>The parent whose client is asking for a token.</summary>
    public string Parent { get; }

    public override SubjectKind Kind => SubjectKind.System;

    string IParentScopedPrincipal.ParentKey => Parent;
}

/// <summary>
/// What a registered client is bound to: the scope key it was issued in, whole, or the parent a member's write at its level issued
/// it at. One or the other, so its admission and its token each take the one it is.
/// </summary>
internal abstract record ClientBinding
{
    private ClientBinding()
    {
    }

    /// <summary>From a row's two columns, which the table holds to exactly one.</summary>
    public static ClientBinding Of(string? scopeKey, string? parent) => (scopeKey, parent) switch
    {
        ({ Length: > 0 } scope, null) => new AtScope(scope),
        (null, { Length: > 0 } key) => new AtParent(key),
        _ => throw new InvalidOperationException("A registered client's row is bound to one scope key or one parent, never both or neither."),
    };

    public abstract T Match<T>(Func<string, T> scope, Func<string, T> parent);

    public sealed record AtScope(string ScopeKey) : ClientBinding
    {
        public override T Match<T>(Func<string, T> scope, Func<string, T> parent) => scope(ScopeKey);
    }

    public sealed record AtParent(string Parent) : ClientBinding
    {
        public override T Match<T>(Func<string, T> scope, Func<string, T> parent) => parent(Parent);
    }
}

/// <summary>
/// A client as Levee's clients unit reads it; <see cref="HandedOver"/> false while it awaits its hand-over; <see cref="Adopted"/>
/// when the owner adopted it under the app's own id. A revoked one is found too, so the id it held is never taken for another client.
/// </summary>
internal sealed record StoredClient(Guid Id, byte[] Hash, ClientBinding Binding, string[] Access, bool HandedOver, bool Revoked, bool Adopted)
{
    /// <summary>Whether a token may be issued to it now, its secret holding.</summary>
    public bool Live => HandedOver && !Revoked;

    /// <summary>
    /// What its tokens name it by (<c>sub</c>): a Levee-made id itself; an adopted one under <c>lvs/</c>, a lead no client the Tool
    /// registers may take, so the app's own id is never a person's, a key's, the system's or the Tool's client's subject. Read from
    /// the row, never the id's spelling, so no change of the app's leads moves it.
    /// </summary>
    public static string Subject(string clientId, bool adopted) => adopted ? ClientText.AdoptedLead + clientId : clientId;
}

/// <summary>Levee's own reads of a registered client and its activation: the store's, in Levee's clients unit.</summary>
internal interface IRegisteredClientStore
{
    /// <summary>The client <paramref name="clientId"/>, revoked or not, read-only.</summary>
    Task<StoredClient?> ResolveAsync(string clientId, CancellationToken ct);

    /// <summary>Whether the client registered as <paramref name="id"/> is still live: what a token issued to it is held to.</summary>
    Task<bool> LiveAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// The live client <paramref name="clientId"/>, let in, recorded active as its token is issued: the row a token binds, locked
    /// until the unit commits, so a revocation either came first and nothing is found, or waits and stops the token where it's used.
    /// </summary>
    Task<StoredClient?> ActivateAsync(string clientId, CancellationToken ct);
}

/// <summary>
/// A registered client's id and secret, each under the app's lead for its kind: the id a public one, the secret 256 random bits, of
/// which only a SHA-256 hash is kept.
/// </summary>
internal static class ClientText
{
    /// <summary>The identity provider's application property, and its token's claim, naming the row a copy was made from.</summary>
    public const string CopyProperty = "levee_scope_client";

    /// <summary>The system subject whose platform unit alone reads and activates a registered client.</summary>
    public const string Resolver = "levee.clients";

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create(ApiKeyText.Alphabet);

    public static (string ClientId, string Secret, byte[] Hash) Make(string lead)
    {
        // The secret carries the lead too, so a secret scanner matching it finds the secret, not only the public id.
        var secret = lead + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (lead + RandomNumberGenerator.GetString(ApiKeyText.Alphabet, ApiKeyText.PrefixLength), secret, ApiKeyText.Hash(secret));
    }

    /// <summary>
    /// What an advisory lock on <paramref name="clientId"/> is taken by, through commit, wherever a client id is claimed outside
    /// a write (the owner's adoption, the Tool's client), so two never both find it free.
    /// </summary>
    public static string Reservation(string clientId) => "levee.client:" + clientId;

    /// <summary>The longest client id an app's own adopted client may have.</summary>
    public const int LongestAdopted = 100;

    /// <summary>The registrar an adopted client's row names: the owner's Tool, not a caller.</summary>
    public const string Adopter = "levee.owner";

    /// <summary>
    /// Why <paramref name="clientId"/> can't be an adopted client's id, or null when it can: RFC 3986's unreserved characters, never
    /// starting with a lead the app lists (<paramref name="leads"/>, of any kind), so it's never read as a credential Levee made.
    /// </summary>
    public static string? Unadoptable(string? clientId, IEnumerable<string> leads) =>
        string.IsNullOrEmpty(clientId) ? "it's empty"
        : clientId.Length > LongestAdopted ? $"it's longer than {LongestAdopted} characters"
        : clientId.AsSpan().IndexOfAnyExcept(Unreserved) >= 0 ? "it has a character other than letters, digits, '-', '.', '_' and '~'"
        : leads.FirstOrDefault(l => clientId.StartsWith(l, StringComparison.Ordinal)) is { } lead ? $"it starts with '{lead}', a lead of the app's credentials"
        : null;

    /// <summary>The lead of an adopted client's subject, which no client of the Tool's takes.</summary>
    public const string AdoptedLead = "lvs/";

    private static readonly System.Buffers.SearchValues<char> Unreserved =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~");

    /// <summary>
    /// Whether <paramref name="clientId"/> is shaped as one Levee registers under <paramref name="leads"/>, current or retired: such
    /// an id is read against the table at every endpoint. None is, where the app declares no lead for registered clients.
    /// </summary>
    public static bool Shaped(string? clientId, CredentialLead? leads) =>
        clientId is not null && leads?.Of(clientId) is { } lead && clientId.Length == lead.Length + ApiKeyText.PrefixLength
        && clientId.AsSpan(lead.Length).IndexOfAnyExcept(Letters) < 0;
}
