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
    Shape = HostComposition.Head + "o.ThirdPartyClients(t => t.Staff()))), beside services.AddLeveeOperations(configuration, o => o.Staff()) where the app composes; MapMcp(...).LeveeResource(\"<YourName>\", \"<your.access>\").LeveeStaffAccess(\"levee.<set>.read\", ...); [SignedIn(Caller.StaffDelegate)] record (string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal with Kind => SubjectKind.Operator; the sign-in decision answering SignInAs.Staff for a third-party client's attempt under the platform's grant.",
    Index = "`t.Staff()`, `.LeveeStaffAccess(...)`, a `[SignedIn(Caller.StaffDelegate)]` record",
    Doc = "docs/sign-in.md#Staff through any MCP client")]
public interface IStaffDelegatePrincipal : IAccessLimitedPrincipal
{
    string Client { get; }
}

/// <summary>
/// Makes the generated mapping's (<c>LeveeSignIn.Principal</c>) staff and staff delegates of the credential Levee's own
/// authentication validated for the very result being mapped, never of claims. Called by that mapping alone; a call written
/// by hand is refused at build (LEVEE020).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class LeveeStaffCredential
{
    /// <summary>
    /// Whether the result <paramref name="user"/> is mapped as is staff's or a staff delegate's: so where the request's
    /// authentication validated such a credential for it, or its claims name either kind. <paramref name="principal"/> is the
    /// app's record made of that credential alone (<paramref name="staff"/> of its subject and sign-in,
    /// <paramref name="delegated"/> of its subject, client and words), a delegate bound to its connection; null where claims
    /// name one that no credential was validated as, where the result merges several schemes' or holds several credentials,
    /// or where the app marks no record of its kind.
    /// </summary>
    public static bool Validated(ClaimsPrincipal user, Func<string, string?, Principal?>? staff, Func<string, string, IReadOnlySet<string>, Principal>? delegated,
        out Principal? principal)
    {
        ArgumentNullException.ThrowIfNull(user);
        principal = null;
        var current = CredentialMapping.Current;
        var mapped = current is not null && current.Maps(user) ? current.Credentials : [];
        if (mapped.Count == 0)
        {
            return user.FindAll(LeveeClaims.Caller).Any(c => c.Value == LeveeClaims.Of(Caller.Staff) || c.Value == LeveeClaims.Of(Caller.StaffDelegate));
        }
        if (mapped.Count > 1 || current!.Succeeded > 1)
        {
            return true;
        }
        var credential = mapped[0];
        if (credential.Kind == Caller.Staff)
        {
            principal = staff?.Invoke(credential.Subject, credential.Session) is { } made && made.Subject == credential.Subject && made is not IAccessLimitedPrincipal
                ? made : null;
        }
        else if (credential.Connection is { } connection && delegated?.Invoke(credential.Subject, connection.Client, credential.Access) is IStaffDelegatePrincipal held
            and Principal made && made.Subject == credential.Subject && held.Client == connection.Client && held.Access.SetEquals(credential.Access))
        {
            StaffDelegation.Keep(made, connection, credential.Recheck);
            principal = made;
        }
        return true;
    }

    /// <summary>Why <paramref name="user"/>, refused, is no one, where its claims name staff or a staff delegate; null otherwise.</summary>
    internal static string? Refused(ClaimsPrincipal? user) =>
        user?.FindAll(LeveeClaims.Caller).Any(c => c.Value == LeveeClaims.Of(Caller.Staff) || c.Value == LeveeClaims.Of(Caller.StaffDelegate)) == true
            ? StaffCredentialChecks.Unvalidated.Format()
            : null;
}

internal static class StaffCredentialChecks
{
    public static readonly RunTimeCheck Unvalidated = new("Sign-in",
        "The request's claims name staff or a staff delegate, which only a credential Levee's own authentication validated makes: a token of "
        + "Levee.Identity's (or Development's, AddLeveeDevelopment()), mapped by one of Levee's entry points (/ops, MapLeveeApi, MCP, MapLeveeConsent). "
        + "Fix: authenticate staff with Levee.Identity's tokens and map the caller where Levee maps it, app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)), "
        + "never of claims a scheme of the app's own makes, nor LeveeSignIn.Principal called in a route of the app's own.");
}

/// <summary>
/// A staff delegate's connection, as its token was validated: the consent the staff gave the client, the platform's staff
/// grant they signed in under, the resource the token is for, and the client. Never the app's to make: bound to the principal
/// the generated mapping made of a validated credential.
/// </summary>
internal sealed record StaffConsent(string Consent, Guid Grant, string Resource, string Client);

/// <summary>
/// What Levee's own authentication of a request validated as staff's or a staff delegate's, as it validated it, before any
/// claims transformation of the Host's: the scheme that authenticated it, its kind, subject and sign-in, a delegate's
/// connection and words, and what a stream it opens asks again.
/// </summary>
internal sealed record ValidatedCredential(string Scheme, Caller Kind, string Subject, string? Session, StaffConsent? Connection,
    IReadOnlySet<string> Access, IRecheckedCredential? Recheck);

/// <summary>
/// Claims that name staff as 0.17's generated mapping made staff of them: the caller and the subject each named once and not
/// blank, a session where one is named, and none of a scope, a parent, a client, words or a holder. A credential that names any
/// of those, or names staff twice, is no staff's.
/// </summary>
internal static class StaffClaims
{
    public static (string Subject, string? Session)? Of(ClaimsPrincipal user) =>
        Single(user, LeveeClaims.Caller) == LeveeClaims.Of(Caller.Staff) && Single(user, LeveeClaims.Subject) is { } subject
        && !user.HasClaim(c => c.Type is LeveeClaims.Scope or LeveeClaims.Parent or LeveeClaims.Client or LeveeClaims.Access or LeveeClaims.Holder)
            ? (subject, Single(user, LeveeClaims.SessionId))
            : null;

    // As the generated mapping reads a claim: its type in any case, present once, not blank.
    private static string? Single(ClaimsPrincipal user, string type) =>
        user.FindAll(type).Take(2).ToList() is [{ Value: var value }] && !string.IsNullOrWhiteSpace(value) ? value : null;
}

/// <summary>
/// The staff and staff delegates' credentials one request's authentication validated, each by the bearer token it validated:
/// a result names its credential by carrying that very token (its properties keep it, and keep it through a transformation or
/// a clone of the result), never by the scheme's name or by the principal object it holds now. Held to the request it was
/// made for (<typeparamref name="TRequest"/>) and to that request's life: found in another, or after it ended, it holds nothing.
/// </summary>
internal sealed class RequestCredentials<TRequest>(TRequest owner) where TRequest : class
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ValidatedCredential> _validated = new(StringComparer.Ordinal);
    private volatile bool _ended;

    public void Add(string token, ValidatedCredential credential)
    {
        lock (_gate)
        {
            _validated[token] = credential;
        }
    }

    /// <summary>What <paramref name="token"/> was validated as, by the scheme a result of it names, for <paramref name="request"/> alone.</summary>
    public ValidatedCredential? Of(TRequest request, string? token, string scheme)
    {
        if (_ended || !ReferenceEquals(request, owner) || token is null)
        {
            return null;
        }
        lock (_gate)
        {
            return _validated.TryGetValue(token, out var credential) && credential.Scheme == scheme ? credential : null;
        }
    }

    /// <summary>Whether it's <paramref name="request"/>'s, still running.</summary>
    public bool Holds(TRequest request) => !_ended && ReferenceEquals(request, owner);

    /// <summary>Its request answered: a context the server reuses for the next one, or a copy kept since, finds nothing here.</summary>
    public void End() => _ended = true;
}

/// <summary>
/// The credentials of the authentication result Levee's entry point maps (a request's default, a policy's merge of several,
/// a route's session read by its own scheme), and how many schemes' results succeeded into it: current only while that entry
/// point runs the app's mapping, never as an ambient lookup of the request, nor after it returns.
/// </summary>
internal sealed record CredentialMapping(IReadOnlyList<ValidatedCredential> Credentials, int Succeeded, ClaimsPrincipal? Result)
{
    private static readonly AsyncLocal<Running?> Mapped = new();

    public static CredentialMapping None { get; } = new([], 0, null);

    /// <summary>
    /// Whether <paramref name="user"/> is the result this is of, or holds only its identities: a principal the app's mapping
    /// reads of anything else (another scheme's result its route read) is that one's, which no credential here is.
    /// </summary>
    public bool Maps(ClaimsPrincipal user) =>
        Result is { } result && (ReferenceEquals(user, result) || user.Identities.Any() && user.Identities.All(i => result.Identities.Any(r => ReferenceEquals(r, i))));

    /// <summary>The mapping a Levee entry point is running now; none outside one, nor in work it started that outlives it.</summary>
    public static CredentialMapping? Current => Mapped.Value?.Mapping;

    /// <summary>
    /// Runs <paramref name="map"/>, the app's mapping of this result, with this current. A task <paramref name="map"/> starts
    /// carries the same holder, which is emptied as the mapping returns: what it asks afterwards is no entry point's.
    /// </summary>
    public async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> map)
    {
        var before = Mapped.Value;
        var running = new Running(this);
        Mapped.Value = running;
        try
        {
            return await map();
        }
        finally
        {
            running.Mapping = null;
            Mapped.Value = before;
        }
    }

    private sealed class Running(CredentialMapping mapping)
    {
        private volatile CredentialMapping? _mapping = mapping;

        public CredentialMapping? Mapping
        {
            get => _mapping;
            set => _mapping = value;
        }
    }
}

internal static class StaffDelegation
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Principal, Bound> Kept = [];

    /// <summary>A delegate's record as Levee made it of a validated credential: its connection, and what a stream it opens asks again.</summary>
    internal sealed record Bound(StaffConsent Connection, IRecheckedCredential? Recheck);

    public static void Keep(Principal principal, StaffConsent connection, IRecheckedCredential? recheck = null) => Kept.AddOrUpdate(principal, new(connection, recheck));

    /// <summary>The connection <paramref name="principal"/> was bound to; null for any principal that isn't a bound staff delegate's.</summary>
    public static StaffConsent? Of(Principal principal) => Kept.TryGetValue(principal, out var bound) ? bound.Connection : null;

    /// <summary>What a stream <paramref name="principal"/>, a bound staff delegate, opens asks again as it runs; null for any other.</summary>
    public static IRecheckedCredential? RecheckOf(Principal principal) => Kept.TryGetValue(principal, out var bound) ? bound.Recheck : null;

    /// <summary>The third-party client that acts for <paramref name="principal"/>: a member's delegate's, or a staff delegate's connection's.</summary>
    public static string? ClientOf(Principal principal) =>
        (principal as IDelegatePrincipal)?.Client ?? (principal as IStaffDelegatePrincipal)?.Client ?? Of(principal)?.Client;
}

/// <summary>
/// Whether a staff connection still holds, as the identity provider that issued it reads it now: its consent live, for that
/// client and subject, and the grant it was issued under. Where it holds, both stay held until the asking call ends, so a
/// revocation commits before the call reads them or after its write, never between. Levee.Identity's Host side answers it
/// where it takes staff's connections; anywhere else nothing does, and a caller that needs it refuses.
/// </summary>
internal interface IStaffStanding
{
    Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct);

    /// <summary>
    /// Whether the connection this call holds still stands by the clock now (its deadline as the app sets it): read again after
    /// whatever the call waited on since it was held. False where this call holds it no longer.
    /// </summary>
    bool Still(string subject, StaffConsent connection);
}
