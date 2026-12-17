using System.ComponentModel;
using System.Security.Claims;

namespace Levee;

/// <summary>
/// A third-party client the platform's staff connected (an MCP client), acting for them: the staff's subject, held to the
/// access words they selected (<see cref="IAccessLimitedPrincipal.Access"/>), holding no membership and no scope.
/// <see cref="Client"/> is the client's id, which the audit keeps beside them. Levee holds it to the staff grant it was issued
/// under and to the connection the staff made, read as each token is used.
/// </summary>
[Brief("A third-party MCP client the platform's staff connect, for staff-only work",
    Shape = HostComposition.Head + "o.ThirdPartyClients(t => t.Staff()))), beside services.AddLeveeOperations(configuration, o => o.Staff()) where the app composes; MapMcp(...).LeveeResource(\"<YourName>\", \"<your.access>\").LeveeStaffAccess(\"levee.<set>.read\", ...); [SignedIn(Caller.StaffDelegate)] record (string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal with Kind => SubjectKind.Operator.",
    Index = "`t.Staff()`, `.LeveeStaffAccess(...)`, a `[SignedIn(Caller.StaffDelegate)]` record",
    Doc = "docs/sign-in.md#Staff through any MCP client")]
public interface IStaffDelegatePrincipal : IAccessLimitedPrincipal
{
    string Client { get; }
}

/// <summary>
/// Holds the generated mapping (<c>LeveeSignIn.Principal</c>) to what the request's token was validated as: a request whose
/// token the Host validated as a staff delegate's makes that delegate, from what was validated, whatever its claims say since.
/// Called by that mapping alone; a call written by hand is refused at build (LEVEE020).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class LeveeDelegation
{
    /// <summary>
    /// Whether the current request's token was validated as a staff delegate's. Where it was, <paramref name="principal"/> is
    /// the app's record <paramref name="make"/> makes of what was validated (subject, client, access words), bound to its
    /// connection; null where the app marks no record for a staff delegate, or its record doesn't hold what it was made of.
    /// </summary>
    public static bool Validated(Func<string, string, IReadOnlySet<string>, Principal>? make, out Principal? principal)
    {
        principal = null;
        if (StaffDelegation.Requested() is not { } taken)
        {
            return false;
        }
        if (make?.Invoke(taken.Subject, taken.Connection.Client, taken.Access) is IStaffDelegatePrincipal held and Principal made
            && made.Subject == taken.Subject && held.Client == taken.Connection.Client && held.Access.SetEquals(taken.Access))
        {
            StaffDelegation.Keep(made, taken.Connection);
            principal = made;
        }
        return true;
    }
}

/// <summary>
/// A staff delegate's connection, as its token was validated: the consent the staff gave the client, the platform's staff
/// grant they signed in under, the resource the token is for, and the client. Never the app's to make: bound to the principal
/// the generated mapping made, or to a job restored from one.
/// </summary>
internal sealed record StaffConsent(string Consent, Guid Grant, string Resource, string Client);

internal static class StaffDelegation
{
    /// <summary>The token's claim naming the platform's staff grant it was issued under.</summary>
    public const string GrantClaim = "levee_staff";

    /// <summary>OpenIddict's claim naming the authorization (the consent) a token was issued under.</summary>
    public const string ConsentClaim = "oi_au_id";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, StaffConsent> Kept = [];

    /// <summary>
    /// What a token validation took of a staff delegate's token: its connection, its subject and its words, as they were then.
    /// Set on its request by the Host that validated it, never on the claims the request carries on to the app.
    /// </summary>
    internal sealed record Token(StaffConsent Connection, string Subject, IReadOnlySet<string> Access)
    {
        /// <summary>What <paramref name="user"/>, a staff delegate's token's claims just validated, carries; null for any other token's.</summary>
        public static Token? Of(ClaimsPrincipal user) =>
            Read(user) is { } connection && Single(user, LeveeClaims.Subject) is { } subject
                ? new(connection, subject, System.Collections.Frozen.FrozenSet.ToFrozenSet(user.FindAll(LeveeClaims.Access).Select(c => c.Value), StringComparer.Ordinal))
                : null;
    }

    private static Func<Token?> _requested = () => null;

    /// <summary>
    /// What the current request's token was validated as, where it was a staff delegate's; null for any other request, or
    /// outside one. Read from the request the Host's validation set it on (<see cref="ReadFrom"/>); a Host that validates no
    /// staff delegate's token sets nothing, and none is ever made.
    /// </summary>
    public static Token? Requested() => _requested();

    /// <summary>Where <see cref="Requested"/> reads the current request's: the Host that validates staff delegates' tokens names it, the same for each.</summary>
    public static void ReadFrom(Func<Token?> requested) => _requested = requested;

    public static void Keep(Principal principal, StaffConsent connection) => Kept.AddOrUpdate(principal, connection);

    /// <summary>The connection <paramref name="principal"/> was bound to; null for any principal that isn't a bound staff delegate's.</summary>
    public static StaffConsent? Of(Principal principal) => Kept.TryGetValue(principal, out var connection) ? connection : null;

    /// <summary>The connection a staff delegate's token carries, each claim once and well formed; null otherwise.</summary>
    public static StaffConsent? Read(ClaimsPrincipal user) =>
        Single(user, LeveeClaims.Caller) == LeveeClaims.Of(Caller.StaffDelegate)
        && Single(user, ConsentClaim) is { } consent && Guid.TryParse(Single(user, GrantClaim), out var grant)
        && Single(user, "aud") is { } resource && Single(user, LeveeClaims.Client) is { } client
            ? new(consent, grant, resource, client)
            : null;

    /// <summary>The third-party client that acts for <paramref name="principal"/>: a member's delegate's, or a staff delegate's connection's.</summary>
    public static string? ClientOf(Principal principal) =>
        (principal as IDelegatePrincipal)?.Client ?? (principal as IStaffDelegatePrincipal)?.Client ?? Of(principal)?.Client;

    private static string? Single(ClaimsPrincipal user, string type) =>
        user.FindAll(type).Take(2).ToList() is [{ Value: { Length: > 0 } value }] && !string.IsNullOrWhiteSpace(value) ? value : null;
}

/// <summary>
/// Whether a staff connection still holds, as the identity provider that issued it reads it now: its consent live, for that
/// client and subject, and the grant it was issued under. Levee.Identity's Host side answers it where it takes staff's
/// connections; anywhere else nothing does, and a caller that needs it refuses.
/// </summary>
internal interface IStaffStanding
{
    Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct);
}
