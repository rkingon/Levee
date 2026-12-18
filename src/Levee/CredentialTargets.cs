namespace Levee;

/// <summary>
/// Where a credential the platform names is bound (<see cref="IApiKeys"/>, <see cref="IRegisteredClients"/> from a platform
/// operation): a scope key, whole (mode and all); a holder in one; or, for a registered client, a parent.
/// </summary>
public sealed record CredentialTarget
{
    private CredentialTarget(string? scopeKey, string? holder, string? parent) => (ScopeKey, Holder, Parent) = (scopeKey, holder, parent);

    /// <summary>The scope key, whole, the credential is bound to; null for a parent's.</summary>
    public string? ScopeKey { get; }

    /// <summary>The holder in <see cref="ScopeKey"/> a key is issued for; null for the scope's own.</summary>
    public string? Holder { get; }

    /// <summary>The parent a registered client is bound to; null for a scope's.</summary>
    public string? Parent { get; }

    /// <summary>The scope key <paramref name="scopeKey"/>, whole: a key there for no holder, or a client there.</summary>
    public static CredentialTarget Scope(string scopeKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        return new(scopeKey, null, null);
    }

    /// <summary>The holder <paramref name="holder"/> in <paramref name="scopeKey"/>: a key alone is issued for one.</summary>
    public static CredentialTarget HolderIn(string scopeKey, string holder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        return new(scopeKey, holder, null);
    }

    /// <summary>The parent <paramref name="parent"/> (an organization): a registered client alone is bound to one.</summary>
    public static CredentialTarget AtParent(string parent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        return new(null, null, parent);
    }

    public override string ToString() => Parent is { } parent ? $"parent {parent}" : Holder is { } holder ? $"{holder} in {ScopeKey}" : $"scope {ScopeKey}";
}

/// <summary>Which credential a receipt is for.</summary>
internal enum ReceiptKind
{
    /// <summary>An API key (<see cref="IApiKeys"/>).</summary>
    ApiKey,

    /// <summary>A registered OAuth client (<see cref="IRegisteredClients"/>).</summary>
    RegisteredClient,
}

/// <summary>
/// A credential asked for and not yet made: what an issuance answers where its secret is the human's to take, never the asking
/// caller's (an AI's client acting for staff). The staff person who asked redeems it, signed in on the Host's own page, before
/// <see cref="RedeemBy"/>; the credential, and its secret, exist only from then.
/// </summary>
/// <param name="Id">The receipt's id, what the page redeems it by.</param>
/// <param name="Kind">The credential it's for.</param>
/// <param name="Target">Where the credential will be bound.</param>
/// <param name="Access">The access words it will hold, in one order.</param>
/// <param name="ExpiresAt">When a key will expire; null for none, and for a client.</param>
/// <param name="RedeemBy">When the receipt lapses unredeemed.</param>
internal sealed record CredentialReceipt(Guid Id, ReceiptKind Kind, CredentialTarget Target, IReadOnlyList<string> Access, DateTimeOffset? ExpiresAt,
    DateTimeOffset RedeemBy)
{
    /// <summary>The third-party client that asked for it, for a staff person's delegate; null where the staff person asked.</summary>
    public string? Client { get; init; }
}

/// <summary>A receipt redeemed: the credential made, and its secret, answered this once to the person on the Host's page.</summary>
/// <param name="Kind">The credential made.</param>
/// <param name="Id">The credential's id.</param>
/// <param name="PublicId">A key's prefix, or a client's <c>client_id</c>.</param>
/// <param name="Secret">The key, or the client's secret.</param>
internal sealed record RedeemedCredential(ReceiptKind Kind, Guid Id, string PublicId, [property: Secret] string Secret);

/// <summary>
/// The credentials a staff person asked for through a delegate, made only once they redeem the receipt themselves: Levee's own,
/// sent by Levee's Host page and Levee's operations, never an app's. Levee.ApiAccess', refused where it isn't composed.
/// </summary>
internal interface ICredentialReceipts
{
    /// <summary>
    /// A receipt for <paramref name="kind"/> at <paramref name="target"/>, held to the caller's words as an issuance is: from a
    /// platform write. <paramref name="request"/> is the caller's, the same across its retries: a repeat answers the same
    /// receipt, a reuse for anything else is refused (<see cref="LeveeErrors.IdempotencyMismatch"/>).
    /// </summary>
    Task<Result<CredentialReceipt>> IssueAsync(ReceiptKind kind, CredentialTarget target, Guid request, IReadOnlyCollection<string> access,
        DateTimeOffset? expiresAt, CancellationToken ct);

    /// <summary>The staff person's own receipts still to redeem, as the Host's Credentials page sends for them; none to any other caller.</summary>
    Task<IReadOnlyList<CredentialReceipt>> PendingAsync(CancellationToken ct);

    /// <summary>
    /// Makes the credential <paramref name="receipt"/> names and answers its secret once: by the staff person who asked, as the
    /// Host's Credentials page sends for them (<see cref="StaffSignedIn"/>), before it lapses, the delegate's consent still
    /// standing. Any other answers
    /// <see cref="LeveeErrors.ReceiptUnavailable"/>, alike; a word no operation declares any more, or now Levee's own, is refused
    /// as an issuance of it is.
    /// </summary>
    Task<Result<RedeemedCredential>> RedeemAsync(Guid receipt, CancellationToken ct);

    /// <summary>Ends <paramref name="receipt"/> unredeemed, as the Host's Credentials page sends for its person: false where it's no open receipt of theirs.</summary>
    Task<bool> CancelAsync(Guid receipt, CancellationToken ct);
}

/// <summary>Levee.ApiAccess' receipts where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedCredentialReceipts(CurrentOperation current) : ICredentialReceipts
{
    private InvalidOperationException Refused(string what) =>
        new(UncomposedApiKeys.Uncomposed.Format(current.Context?.Descriptor.Name ?? "An operation", nameof(ICredentialReceipts), what));

    public Task<Result<CredentialReceipt>> IssueAsync(ReceiptKind kind, CredentialTarget target, Guid request, IReadOnlyCollection<string> access,
        DateTimeOffset? expiresAt, CancellationToken ct) => throw Refused("issue a receipt");

    public Task<IReadOnlyList<CredentialReceipt>> PendingAsync(CancellationToken ct) => throw Refused("list receipts");

    public Task<Result<RedeemedCredential>> RedeemAsync(Guid receipt, CancellationToken ct) => throw Refused("redeem a receipt");

    public Task<bool> CancelAsync(Guid receipt, CancellationToken ct) => throw Refused("cancel a receipt");
}

/// <summary>
/// The access words Levee's own operations declare, under its reserved lead: never issued to a key or a client, whoever holds
/// them, so a credential an app hands out never reaches the platform's administration.
/// </summary>
internal static class ReservedAccess
{
    public const string Lead = "levee.";

    public static bool Is(string word) => word.StartsWith(Lead, StringComparison.Ordinal);
}
