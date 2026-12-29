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
[Brief("A client's access words changed, its secret kept (no revoke and reissue)",
    Shape = "In the write that may revoke it: IRegisteredClients.ChangeAccessAsync(id, add, remove), words to add and to remove; a removal stops its tokens at once.",
    Index = "`IRegisteredClients.ChangeAccessAsync`",
    Doc = "docs/sign-in.md#A client's access changed")]
[ProvidedByModule("Levee.ApiAccess")]
public interface IRegisteredClients
{
    /// <summary>
    /// Registers a client in the operation's scope, limited to <paramref name="access"/> (operations' access words), its id
    /// <paramref name="id"/>, so a repeat of the write conflicts rather than registering a second. From a scope's write. Refused
    /// with <see cref="LeveeErrors.AccessUnknown"/> for a word no operation declares and <see cref="LeveeErrors.AccessBeyondIssuer"/>
    /// for one its caller doesn't hold, as <see cref="IApiKeys.IssueAsync(Guid, IReadOnlyCollection{string}, DateTimeOffset?, CancellationToken)"/> is. The client is pending until its first token.
    /// </summary>
    Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct);

    /// <summary>
    /// As <see cref="IssueAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/>, but the client is let in only once <see cref="HandOverAsync"/> records its secret delivered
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

    /// <summary>
    /// Registers a client at <paramref name="target"/>, a scope key whole or a parent, let in as it's issued, as
    /// <see cref="IssueAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/> limits one: from a platform write
    /// (<c>Platform = true</c>), the platform's own back office answered the secret. A holder is no client's target
    /// (<see cref="LeveeErrors.InvalidInput"/>).
    /// </summary>
    Task<Result<IssuedClient>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IRegisteredClients), "IssueAsync(target, ...)"));

    /// <summary>Revokes the client <paramref name="id"/> at <paramref name="target"/>, exactly: from a platform write. False where there's no such client unrevoked.</summary>
    Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IRegisteredClients), "RevokeAsync(target, ...)"));

    /// <summary>The clients at <paramref name="target"/>, exactly, never their secret: from a platform operation, never a [Cached] one.</summary>
    Task<IReadOnlyList<RegisteredClient>> ListAsync(CredentialTarget target, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IRegisteredClients), "ListAsync(target, ...)"));

    /// <summary>
    /// Changes the access words of the scope's client <paramref name="id"/>, its secret unchanged: <paramref name="add"/> joins what
    /// it holds and <paramref name="remove"/> leaves it, so two changes at once never undo each other. Only added words are held to
    /// the caller, as <see cref="IssueAsync(Guid, IReadOnlyCollection{string}, CancellationToken)"/> holds a client's words; a word
    /// removed may be one the caller lacks, or no operation declares any more. A removal stops every token the client holds at
    /// once (its next one carries what's left); an addition arrives with its next token. Refused with <see cref="LeveeErrors.InvalidInput"/>
    /// when it names no word, names one both ways, or would leave the client none (revoke it instead). False where the scope has
    /// no such client unrevoked, as <see cref="RevokeAsync(Guid, CancellationToken)"/> answers. From the write it was issued in's
    /// scope or parent.
    /// </summary>
    Task<Result<bool>> ChangeAccessAsync(Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IRegisteredClients), "ChangeAccessAsync(...)"));

    /// <summary>
    /// As <see cref="ChangeAccessAsync(Guid, IReadOnlyCollection{string}, IReadOnlyCollection{string}, CancellationToken)"/>, for the
    /// client <paramref name="id"/> at <paramref name="target"/>, exactly: from a platform write.
    /// </summary>
    Task<Result<bool>> ChangeAccessAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct) =>
        throw new NotSupportedException(CredentialTargetChecks.Unimplemented.Format(GetType().Name, nameof(IRegisteredClients), "ChangeAccessAsync(target, ...)"));
}

/// <summary>Levee.ApiAccess' clients where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedRegisteredClients(CurrentOperation current) : IRegisteredClients
{
    private InvalidOperationException Refused(string what) =>
        new(UncomposedApiKeys.Uncomposed.Format(current.Context?.Descriptor.Name ?? "An operation", nameof(IRegisteredClients), what));

    public Task<Result<IssuedClient>> IssueAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct) => throw Refused("issue a client");

    public Task<Result<IssuedClient>> IssueForHandOverAsync(Guid id, IReadOnlyCollection<string> access, CancellationToken ct) => throw Refused("issue a client to hand over");

    public Task<bool> HandOverAsync(Guid id, CancellationToken ct) => throw Refused("hand a client over");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke a client");

    public Task<IReadOnlyList<RegisteredClient>> ListAsync(CancellationToken ct) => throw Refused("list clients");

    public Task<Result<IssuedClient>> IssueAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> access, CancellationToken ct) => throw Refused("issue a client at a target");

    public Task<bool> RevokeAsync(CredentialTarget target, Guid id, CancellationToken ct) => throw Refused("revoke a client at a target");

    public Task<IReadOnlyList<RegisteredClient>> ListAsync(CredentialTarget target, CancellationToken ct) => throw Refused("list clients at a target");

    public Task<Result<bool>> ChangeAccessAsync(Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct) =>
        throw Refused("change a client's access");

    public Task<Result<bool>> ChangeAccessAsync(CredentialTarget target, Guid id, IReadOnlyCollection<string> add, IReadOnlyCollection<string> remove, CancellationToken ct) =>
        throw Refused("change a client's access at a target");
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
        : base(IdentitySender.Subject)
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
/// when the owner adopted it under the app's own id; <see cref="Generation"/> raised by each change that removed a word, which a
/// token issued before is held to. A revoked one is found too, so the id it held is never taken for another client.
/// </summary>
internal sealed record StoredClient(Guid Id, byte[] Hash, ClientBinding Binding, string[] Access, bool HandedOver, bool Revoked, bool Adopted, int Generation)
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

    /// <summary>
    /// Whether the client registered as <paramref name="id"/> is still live, and no word was removed from it since the token of
    /// <paramref name="generation"/> was issued: what a token issued to it is held to.
    /// </summary>
    Task<bool> LiveAsync(Guid id, int generation, CancellationToken ct);

    /// <summary>
    /// The live client <paramref name="clientId"/>, let in, recorded active as its token is issued, if it still holds exactly
    /// <paramref name="access"/> at <paramref name="generation"/> (what its admission was asked against): the row a token binds,
    /// locked until the unit commits, so a revocation or a change either came first and nothing is found, or waits and stops the
    /// token where it's used.
    /// </summary>
    Task<StoredClient?> ActivateAsync(string clientId, IReadOnlyCollection<string> access, int generation, CancellationToken ct);
}

