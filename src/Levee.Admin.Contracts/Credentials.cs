namespace Levee.Admin;

[LeveeModuleOperation("api_access")]
[Operation("levee.keys.list", "levee.credentials.read", Platform = true,
    Summary = "The API keys at a scope key (its own, or one holder's there), never their secret.")]
public sealed record ListKeys(string ScopeKey, string? Holder = null) : IOperation<IReadOnlyList<KeyListed>>;

public sealed record KeyListed(Guid Id, string Prefix, IReadOnlyList<string> Access, string IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt, string? Holder);

/// <summary>
/// Asks for an API key at <c>ScopeKey</c> (or for <c>Holder</c> there) holding <c>Access</c>: no key is made, and no secret is
/// answered here. The staff person who asked takes it on the Host's own page, signed in, before <see cref="CredentialAsked.RedeemBy"/>.
/// <c>Request</c> is the caller's, the same across its retries.
/// </summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.keys.issue", "levee.credentials.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Summary = "Asks for an API key at a scope key; the staff person takes its secret on the Host's page.")]
public sealed record IssueKey(Guid Request, string ScopeKey, [property: HandsOutAccess] IReadOnlyList<string> Access, string? Holder = null, DateTimeOffset? ExpiresAt = null)
    : IOperation<CredentialAsked>;

/// <summary>Revokes the key <c>Id</c> at <c>ScopeKey</c> (and <c>Holder</c>) at once: false where there's no such key unrevoked.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.keys.revoke", "levee.credentials.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Revokes an API key at a scope key.")]
public sealed record RevokeKey(Guid Id, string ScopeKey, string? Holder = null) : IOperation<bool>;

/// <summary>The OAuth clients registered at <c>ScopeKey</c>, or at the organization <c>Organization</c>: one of the two.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.clients.list", "levee.credentials.read", Platform = true,
    Summary = "The OAuth clients at a scope key or an organization, never their secret.")]
public sealed record ListClients(string? ScopeKey = null, string? Organization = null) : IOperation<IReadOnlyList<ClientListed>>;

/// <param name="State">pending, active, revoked or awaiting_hand_over.</param>
public sealed record ClientListed(Guid Id, string ClientId, IReadOnlyList<string> Access, string IssuedBy, DateTimeOffset IssuedAt, string State);

/// <summary>Asks for an OAuth client at <c>ScopeKey</c> or the organization <c>Organization</c>, as <see cref="IssueKey"/> asks for a key.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.clients.issue", "levee.credentials.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Summary = "Asks for an OAuth client at a scope key or an organization; the staff person takes its secret on the Host's page.")]
public sealed record IssueClient(Guid Request, [property: HandsOutAccess] IReadOnlyList<string> Access, string? ScopeKey = null, string? Organization = null) : IOperation<CredentialAsked>;

/// <summary>Revokes the client <c>Id</c> at once: no token is issued to it again, and none it holds is honored.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.clients.revoke", "levee.credentials.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Revokes an OAuth client at a scope key or an organization.")]
public sealed record RevokeClient(Guid Id, string? ScopeKey = null, string? Organization = null) : IOperation<bool>;

/// <summary>
/// Changes the words of the client <c>Id</c> at <c>ScopeKey</c> or the organization <c>Organization</c>, its secret unchanged:
/// <c>Add</c> joins them and <c>Remove</c> leaves them. A word removed stops every token it holds at once; one added arrives with
/// its next token. False where there's no such client unrevoked; refused where it would be left no word (revoke it instead).
/// </summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.clients.change_access", "levee.credentials.write", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true,
    Summary = "Adds and removes access words of an OAuth client at a scope key or an organization, its secret unchanged.")]
public sealed record ChangeClientAccess(Guid Id, [property: HandsOutAccess] IReadOnlyList<string> Add, IReadOnlyList<string> Remove, string? ScopeKey = null, string? Organization = null)
    : IOperation<bool>;

/// <summary>A credential asked for: a receipt the staff person who asked redeems on the Host's own page, signed in.</summary>
/// <param name="Receipt">What the page names it by.</param>
/// <param name="RedeemBy">When it lapses unredeemed.</param>
public sealed record CredentialAsked(Guid Receipt, DateTimeOffset RedeemBy);

/// <summary>The calling staff person's receipts still to redeem: for the Host's page, never a client's.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.credentials.pending", "levee.credentials.read", Platform = true, Internal = true,
    Summary = "The calling staff person's credentials asked for and not yet taken.")]
public sealed record PendingCredentials : IOperation<IReadOnlyList<CredentialPending>>;

/// <param name="Kind">api_key or registered_client.</param>
/// <param name="Target">Where it will be bound, as a person reads it.</param>
/// <param name="Client">The AI's client that asked for it; null where the person asked themselves.</param>
public sealed record CredentialPending(Guid Receipt, string Kind, string Target, IReadOnlyList<string> Access, DateTimeOffset? ExpiresAt, string? Client,
    DateTimeOffset RedeemBy);

/// <summary>
/// Makes the credential <c>Receipt</c> names and answers its secret, this once: by the staff person who asked, signed in on the
/// Host's own page, never a client.
/// </summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.credentials.redeem", "levee.credentials.write", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts,
    Summary = "Takes a credential asked for, answering its secret once.")]
public sealed record RedeemCredential(Guid Receipt) : IOperation<CredentialTaken>;

/// <param name="PublicId">A key's prefix, or a client's client_id.</param>
/// <param name="Secret">The key, or the client's secret: shown once, kept nowhere.</param>
public sealed record CredentialTaken(string Kind, Guid Id, string PublicId, [property: Secret] string Secret);

/// <summary>Declines a credential asked for: false where it's no open receipt of the caller's.</summary>
[LeveeModuleOperation("api_access")]
[Operation("levee.credentials.cancel", "levee.credentials.write", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent,
    Summary = "Declines a credential asked for.")]
public sealed record CancelCredential(Guid Receipt) : IOperation<bool>;
