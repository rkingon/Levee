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
/// Holds the generated mapping (<c>LeveeSignIn.Principal</c>) to what a staff delegate's token was validated as carrying,
/// binding the app's record to it. Called by that mapping alone; a call written by hand is refused at build (LEVEE020).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class LeveeDelegation
{
    /// <summary>
    /// <paramref name="principal"/>, bound to the connection <paramref name="user"/>'s token carries where the Host validated
    /// that very token and they agree; unbound otherwise.
    /// </summary>
    public static Principal Bound(Principal principal, ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(user);
        if (principal is IStaffDelegatePrincipal held && StaffDelegation.Validated(user) is { } taken && StaffDelegation.Read(user) == taken.Connection
            && taken.Connection.Client == held.Client && taken.Subject == principal.Subject && taken.Access.SetEquals(held.Access))
        {
            StaffDelegation.Keep(principal, taken.Connection);
        }
        return principal;
    }

    /// <summary>
    /// <paramref name="named"/>, the kind <paramref name="user"/>'s claims name; null where the Host validated them as a staff
    /// delegate's token and they name another kind since, which makes no one.
    /// </summary>
    public static string? Caller(ClaimsPrincipal user, string? named)
    {
        ArgumentNullException.ThrowIfNull(user);
        return StaffDelegation.Validated(user) is null || named == LeveeClaims.Of(Levee.Caller.StaffDelegate) ? named : null;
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

    /// <summary>What a token validation took: its connection, its subject and its words, as they were then.</summary>
    internal sealed record Token(StaffConsent Connection, string Subject, IReadOnlySet<string> Access);

    // The very claims a token validation took, never claims made anywhere else with the same values, nor these changed since.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClaimsPrincipal, Token> Taken = [];

    /// <summary>Marks <paramref name="user"/> the claims of a staff delegate's token the Host validated, as it validated them.</summary>
    public static void Validate(ClaimsPrincipal user)
    {
        if (Read(user) is { } connection && Single(user, LeveeClaims.Subject) is { } subject)
        {
            Taken.AddOrUpdate(user, new(connection, subject,
                System.Collections.Frozen.FrozenSet.ToFrozenSet(user.FindAll(LeveeClaims.Access).Select(c => c.Value), StringComparer.Ordinal)));
        }
    }

    /// <summary>What <paramref name="user"/> was validated as carrying; null for claims no validation took.</summary>
    public static Token? Validated(ClaimsPrincipal user) => Taken.TryGetValue(user, out var token) ? token : null;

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
