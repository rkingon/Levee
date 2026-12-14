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

    Task<bool> LiveAsync(Guid id, string subject, CancellationToken ct);
}

internal static class StaffText
{
    /// <summary>The system subject whose platform unit alone matches staff and checks a staff token's grant.</summary>
    public const string Matcher = "levee.staff";

    /// <summary>An email domain as a grant and an address's are compared: upper-cased, a leading <c>@</c> dropped; null for none.</summary>
    public static string? Domain(string? domain)
    {
        var trimmed = domain?.Trim().TrimStart('@');
        return !string.IsNullOrEmpty(trimmed) && trimmed.Length <= 253 && trimmed.Contains('.', StringComparison.Ordinal)
            && !trimmed.StartsWith('.') && !trimmed.EndsWith('.') && !trimmed.Contains("..", StringComparison.Ordinal)
            && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
            ? trimmed.ToUpperInvariant()
            : null;
    }
}

internal static class StaffChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Undeclared = new(Area,
        "{0} asked IStaff to {1}, and AddLeveeOperations doesn't declare staff, so no grant would match anyone. "
        + "Fix: declare it where the app composes its operations, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Staff()).");

    public static readonly RunTimeCheck Uncomposed = new(Area,
        "{0} asked IStaff to {1}, and the app doesn't compose Levee.Identity, which keeps the platform's staff. "
        + "Fix: reference the Levee.Identity package from the project that declares the app's context, <PackageReference Include=\"Levee.Identity\" />, "
        + "declare o.Staff() where the app composes its operations, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants.");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IStaff was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: grant, revoke and list staff in the handler of the platform's operation, awaited before it returns.");

    public static readonly RunTimeCheck OutsidePlatform = new(Area,
        "{0} asked IStaff to {1} {2}: staff are the platform's to grant. Fix: {3}.");

    public static readonly RunTimeCheck ListCached = new(Area,
        "{0} listed staff from a [Cached] read, and a grant's match is recorded as someone signs in, outside any write's generation, so a kept answer would go stale. "
        + "Fix: take [Cached] off the read.");
}
