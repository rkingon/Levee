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
/// Holds the generated mapping (<c>LeveeSignIn.Principal</c>) to what a token was validated as: the principal a staff
/// delegate's token authenticated, as the Host's claims transformation left it, makes that delegate, from what was validated,
/// whatever its claims say since. Called by that mapping alone; a call written by hand is refused at build (LEVEE020).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class LeveeDelegation
{
    /// <summary>
    /// Whether <paramref name="user"/> carries a staff delegate's validated token. Where it's that token's authentication
    /// result, <paramref name="principal"/> is the app's record <paramref name="make"/> makes of what was validated (subject,
    /// client, access words), bound to its connection; null where the app marks no record for a staff delegate, its record
    /// doesn't hold what it was made of, or <paramref name="user"/> merges that result with another's, which is no one.
    /// </summary>
    public static bool Validated(ClaimsPrincipal user, Func<string, string, IReadOnlySet<string>, Principal>? make, out Principal? principal)
    {
        ArgumentNullException.ThrowIfNull(user);
        principal = null;
        var (carried, taken) = StaffDelegation.Evidence(user);
        if (carried == StaffDelegation.Carried.None)
        {
            return false;
        }
        if (taken is not null && make?.Invoke(taken.Subject, taken.Connection.Client, taken.Access) is IStaffDelegatePrincipal held and Principal made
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

    /// <summary>What a token validation took of a staff delegate's token: its connection, its subject and its words, as they were then.</summary>
    internal sealed record Token(StaffConsent Connection, string Subject, IReadOnlySet<string> Access)
    {
        /// <summary>What <paramref name="user"/>, a staff delegate's token's claims just validated, carries; null for any other token's.</summary>
        public static Token? Of(ClaimsPrincipal user) =>
            Read(user) is { } connection && Single(user, LeveeClaims.Subject) is { } subject
                ? new(connection, subject, System.Collections.Frozen.FrozenSet.ToFrozenSet(user.FindAll(LeveeClaims.Access).Select(c => c.Value), StringComparer.Ordinal))
                : null;
    }

    /// <summary>What a principal carries of a staff delegate's validated token.</summary>
    internal enum Carried
    {
        /// <summary>Nothing: its claims are all it is.</summary>
        None,

        /// <summary>It's the authentication result of such a token, as validated or as the Host's claims transformation left it.</summary>
        Result,

        /// <summary>It holds an identity of such a result beside others, merged by a policy of several schemes: no one's.</summary>
        Merged,
    }

    // Keyed by the authentication result itself, never by the request: the request may hold another scheme's result too (a
    // route reading its session's cookie beside the bearer default), which is mapped of its own claims.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClaimsPrincipal, Token> Results = [];

    // Each identity of such a result, so a principal merging one with another scheme's is told apart from either.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClaimsIdentity, Token> Identities = [];

    /// <summary>Marks <paramref name="validated"/>, the principal a staff delegate's token was just validated as, with what it took.</summary>
    public static void Validate(ClaimsPrincipal validated, Token token)
    {
        Results.AddOrUpdate(validated, token);
        foreach (var identity in validated.Identities)
        {
            Identities.AddOrUpdate(identity, token);
        }
    }

    /// <summary>
    /// Carries what <paramref name="from"/> was validated as to <paramref name="to"/>, the principal the Host's claims transformation
    /// made of it, whether changed in place, copied or made anew.
    /// </summary>
    public static void Carry(ClaimsPrincipal from, ClaimsPrincipal to)
    {
        if (Evidence(from) is (Carried.Result, { } token))
        {
            Validate(to, token);
        }
    }

    /// <summary>
    /// What <paramref name="user"/> carries: a result, the principal marked as validated or one of that result's identities
    /// alone (the same identities wrapped anew); merged, one of them beside an identity of anything else.
    /// </summary>
    public static (Carried Carried, Token? Token) Evidence(ClaimsPrincipal user)
    {
        if (Results.TryGetValue(user, out var result))
        {
            return (Carried.Result, result);
        }
        var marked = user.Identities.Select(i => Identities.TryGetValue(i, out var token) ? token : null).ToList();
        return marked.All(t => t is null) ? (Carried.None, null)
            : marked.Distinct().Count() == 1 ? (Carried.Result, marked[0])
            : (Carried.Merged, null);
    }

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
