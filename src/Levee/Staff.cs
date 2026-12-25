namespace Levee;

/// <summary>
/// The platform's staff, granted by address or by email domain: Levee's one table, declared with <c>o.Staff()</c>, granted
/// and revoked in the platform's write. With no staff yet, the first grant is sent by the platform's own server (its client
/// registered by the Tool, <c>LeveeIdentitySetup.PlatformClientAsync</c>); the owner writes none. Levee.Identity matches a person to a grant as they sign in (an address they verified,
/// or one in the domain), from then on by their subject, and tells the app's sign-in decision (<c>attempt.Staff</c>); a
/// grant revoked ends a staff token it issued from its next call.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "o.Staff() declared; IStaff in a platform write: GrantAsync(address), GrantDomainAsync(domain), RevokeAsync(id); ListAsync(); the first grant sent by the platform's client (LeveeIdentitySetup.PlatformClientAsync). The decision admits attempt.Staff as SignInAs.Staff.",
    Index = "`IStaff` in a platform write",
    Doc = "docs/sign-in.md#Staff granted by the platform")]
[ProvidedByModule("Levee.Identity")]
public interface IStaff
{
    /// <summary>
    /// Grants staff to the person who first signs in with <paramref name="address"/> (an email or a phone number) verified, or
    /// answers the grant already live for it. From the platform's write. Refused with <see cref="LeveeErrors.InvalidInput"/>
    /// for an address that's neither.
    /// </summary>
    Task<Result<StaffGrant>> GrantAsync(string address, CancellationToken ct);

    /// <summary>
    /// Grants staff to everyone who signs in with a verified email at <paramref name="domain"/> (<c>example.com</c>), or answers
    /// the grant already live for it. From the platform's write. Refused with <see cref="LeveeErrors.InvalidInput"/> for what
    /// isn't a domain.
    /// </summary>
    Task<Result<StaffGrant>> GrantDomainAsync(string domain, CancellationToken ct);

    /// <summary>
    /// Revokes the grant <paramref name="id"/>: everyone it matched is staff by it no longer, from their next call. False when
    /// no grant by that id is live. From the platform's write.
    /// </summary>
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);

    /// <summary>Every grant, live and revoked, each with whom it matched. From the platform's operation, never a [Cached] one.</summary>
    Task<IReadOnlyList<StaffGrant>> ListAsync(CancellationToken ct);
}

/// <summary>
/// A grant of staff: to one target, <paramref name="To"/> an address or a domain as <paramref name="Target"/> says, who granted
/// it and when, when it was revoked, and the subjects it matched.
/// </summary>
public sealed record StaffGrant(Guid Id, StaffTarget Target, [property: Personal] string To, string GrantedBy, DateTimeOffset GrantedAt, DateTimeOffset? RevokedAt,
    IReadOnlyList<string> Subjects);

/// <summary>What a staff grant is to: one, never both.</summary>
public enum StaffTarget
{
    /// <summary>An address, canonical (an email upper-cased, a phone its <c>+</c> and digits): the first person to sign in with it verified.</summary>
    Address,

    /// <summary>An email domain, upper-cased: each person who signs in with a verified email there.</summary>
    Domain,
}

/// <summary>Levee.Identity's matching of a signing-in person to a grant, and its check of a staff token's grant, in Levee's staff unit.</summary>
internal interface IStaffStore
{
    Task<Guid?> MatchAsync(string subject, IReadOnlyList<string> addresses, CancellationToken ct);

    /// <summary>Whether <see cref="MatchAsync"/> would match one of <paramref name="addresses"/> to a live grant; nothing is matched.</summary>
    Task<bool> AdmitsAsync(IReadOnlyList<string> addresses, CancellationToken ct);

    Task<bool> LiveAsync(Guid id, string subject, CancellationToken ct);

    /// <summary>
    /// Whether grant <paramref name="id"/> is live and matched <paramref name="subject"/>, held so in the asking call's own
    /// transaction to its commit: a revocation commits before it's read, or after the call's write.
    /// </summary>
    Task<bool> HoldAsync(Guid id, string subject, CancellationToken ct);
}

/// <summary>
/// A destructive call a staff member's caller asked for, as it waits for their approval: who asked (their subject, and the
/// client and consent where a client they connected asked), the operation, where it runs, its input as the wire wrote it and
/// that input's hash.
/// </summary>
internal sealed record StaffApproval(Guid Id, string Subject, string? Client, string? Consent, Guid? Grant, string Operation, string Scope, string Hash, string Input,
    DateTimeOffset AskedAt);

/// <summary>
/// Levee.Identity's approvals of destructive calls, in the app's database: one asked is kept for its staff member, approved by
/// them on the provider's page, and spent once by the very call, in that call's own transaction.
/// </summary>
internal interface IStaffApprovals
{
    /// <summary>
    /// One live grant of <paramref name="subject"/>'s held to the asking unit's commit, as a session's call is kept: false where
    /// they hold none.
    /// </summary>
    Task<bool> HeldAsync(string subject, CancellationToken ct);

    /// <summary>
    /// Keeps the call asked for, or answers the one already waiting for exactly it: its receipt. Asked through a connection, its
    /// grant is held to the asking unit's commit first, and null answered where it isn't live.
    /// </summary>
    Task<Guid?> AskAsync(StaffApproval asked, CancellationToken ct);

    /// <summary>The calls waiting for <paramref name="subject"/>'s approval, newest first.</summary>
    Task<IReadOnlyList<StaffApproval>> PendingAsync(string subject, CancellationToken ct);

    /// <summary>Approves <paramref name="subject"/>'s own waiting call <paramref name="id"/>, while they're staff: false otherwise.</summary>
    Task<bool> ApproveAsync(Guid id, string subject, CancellationToken ct);

    /// <summary>Spends an approval of exactly this call through the call's own transaction: false where none is waiting.</summary>
    Task<bool> SpendAsync(StaffApproval call, CancellationToken ct);
}

/// <summary>Levee.Identity's staff where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedStaff(CurrentOperation current) : IStaff
{
    public static readonly RunTimeCheck Uncomposed = new("Security",
        "{0} asked IStaff to {1}, and the app doesn't compose Levee.Identity, which keeps the platform's staff. "
        + "Fix: reference the Levee.Identity package from the project that declares the app's context, <PackageReference Include=\"Levee.Identity\" />, "
        + "declare o.Staff() where the app composes its operations, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(UncomposedStaff.Uncomposed.Format(Who, what));

    public Task<Result<StaffGrant>> GrantAsync(string address, CancellationToken ct) => throw Refused("grant staff");

    public Task<Result<StaffGrant>> GrantDomainAsync(string domain, CancellationToken ct) => throw Refused("grant staff");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke staff");

    public Task<IReadOnlyList<StaffGrant>> ListAsync(CancellationToken ct) => throw Refused("list staff");
}
