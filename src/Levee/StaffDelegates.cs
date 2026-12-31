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
    /// Whether the mapping of <paramref name="user"/> is decided here: where a Levee entry point maps one credential its own
    /// authentication validated, <paramref name="user"/> must be the copy of that credential the entry point handed out, and
    /// staff or a staff delegate is made of it alone (<paramref name="staff"/> of its subject and sign-in,
    /// <paramref name="delegated"/> of its subject, client and words, a delegate bound to its connection); any other user
    /// there is no one. Elsewhere, claims that name staff or a staff delegate are no one. Not decided (false): the claims of
    /// <paramref name="user"/> make the caller.
    /// </summary>
    public static bool Validated(ClaimsPrincipal user, Func<string, string?, Principal?>? staff, Func<string, string, IReadOnlySet<string>, Principal>? delegated,
        out Principal? principal)
    {
        ArgumentNullException.ThrowIfNull(user);
        principal = null;
        if (CredentialMapping.Current is { Selection: { Outcome: SelectionOutcome.Proven, Capture: { } capture } } current)
        {
            if (!ReferenceEquals(user, current.Handed))
            {
                return true;
            }
            if (capture.Credential is { Kind: Caller.Staff } held)
            {
                principal = staff?.Invoke(held.Subject, held.Session) is { } made && made.Subject == held.Subject && made is not IAccessLimitedPrincipal ? made : null;
                return true;
            }
            if (capture.Credential is { Kind: Caller.StaffDelegate } connected)
            {
                if (connected.Connection is { } connection && delegated?.Invoke(connected.Subject, connection.Client, connected.Access) is IStaffDelegatePrincipal bound
                    and Principal made && made.Subject == connected.Subject && bound.Client == connection.Client && bound.Access.SetEquals(connected.Access))
                {
                    StaffDelegation.Keep(made, connection, connected.Recheck);
                    principal = made;
                }
                return true;
            }
            return Names(user);
        }
        return Names(user);
    }

    private static bool Names(ClaimsPrincipal user) =>
        user.FindAll(LeveeClaims.Caller).Any(c => c.Value == LeveeClaims.Of(Caller.Staff) || c.Value == LeveeClaims.Of(Caller.StaffDelegate));

    /// <summary>Why <paramref name="user"/>, refused, is no one, where its claims name staff or a staff delegate; null otherwise.</summary>
    internal static string? Refused(ClaimsPrincipal? user) =>
        user is not null && Names(user) ? StaffCredentialChecks.Unvalidated.Format() : null;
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
    IReadOnlySet<string> Access, IRecheckedCredential? Recheck)
{
    /// <summary>
    /// A credential as its claims name it, read as the generated mapping reads them: its kind and subject each named once and
    /// not blank; null where they name neither. Development's sign-in is staff only in 0.17's shape, and otherwise names what
    /// the app's own form asked (its fields are the app's vocabulary, not Levee's): null, so it maps as the app's own claims.
    /// </summary>
    public static ValidatedCredential? Of(string scheme, ClaimsPrincipal claims, bool development = false, IRecheckedCredential? recheck = null)
    {
        if (development)
        {
            return StaffClaims.Of(claims) is var (staff, staffSession)
                ? new(scheme, Caller.Staff, staff, staffSession, null, System.Collections.Frozen.FrozenSet<string>.Empty, recheck)
                : null;
        }
        var kind = CredentialClaims.Single(claims, LeveeClaims.Caller) is { } named ? LeveeClaims.Parse(named) : null;
        // Staff are made only of what Levee's own validation kept of a staff token (or Development's 0.17 shape), never read here.
        if (kind is null or Caller.Staff or Caller.StaffDelegate || CredentialClaims.Single(claims, LeveeClaims.Subject) is not { } subject)
        {
            return null;
        }
        return new(scheme, kind.Value, subject, CredentialClaims.Single(claims, LeveeClaims.SessionId), null, CredentialClaims.Access(claims), recheck);
    }
}

/// <summary>A credential's claims read as the generated mapping reads them.</summary>
internal static class CredentialClaims
{
    // Its type in any case, present once, not blank: one present twice is refused, never one of them chosen.
    public static string? Single(ClaimsPrincipal user, string type) =>
        user.FindAll(type).Take(2).ToList() is [{ Value: var value }] && !string.IsNullOrWhiteSpace(value) ? value : null;

    public static IReadOnlySet<string> Access(ClaimsPrincipal user) =>
        System.Collections.Frozen.FrozenSet.ToFrozenSet(user.FindAll(LeveeClaims.Access).Select(c => c.Value), StringComparer.Ordinal);
}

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
/// The selection a Levee entry point is mapping now, and the one user it handed the app's mapping: current only while that
/// entry point runs the mapping, never as an ambient lookup of the request, nor after it returns.
/// </summary>
internal sealed class CredentialMapping(EvidenceSelection selection, ClaimsPrincipal? handed)
{
    private static readonly AsyncLocal<Running?> Mapped = new();

    public EvidenceSelection Selection { get; } = selection;

    /// <summary>The user the mapping was handed: under a proven credential, the one principal it may map.</summary>
    public ClaimsPrincipal? Handed { get; } = handed;

    /// <summary>The mapping a Levee entry point is running now; none outside one, nor in work it started that outlives it.</summary>
    public static CredentialMapping? Current => Mapped.Value?.Mapping;

    /// <summary>
    /// Runs <paramref name="map"/>, the app's mapping, with this current, and holds what it made to the credential it was
    /// made of. A task <paramref name="map"/> starts carries the same holder, which is emptied as the mapping returns.
    /// </summary>
    public async ValueTask<Principal?> RunAsync(Func<ValueTask<Principal?>> map)
    {
        var before = Mapped.Value;
        var running = new Running(this);
        Mapped.Value = running;
        try
        {
            var made = await map();
            return made is null || Selection.Outcome != SelectionOutcome.Proven || CredentialCeiling.Holds(made, Selection.Capture!) ? made : null;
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

/// <summary>
/// What a mapping may make of a credential Levee validated, whoever wrote the mapping: never wider than the credential. Its
/// subject the credential's; every limit the credential's kind carries present on the record and the credential's own (a
/// client's scope, words and holder, a delegate's scope, client and words, a parent's delegate's parent, client and words, a parent client's parent, a guest's partition, a
/// staff delegate's connection); its sign-in the credential's where it takes one; staff's mark only on staff's own; never
/// anonymous, the system or a job. A record narrower than the credential (a person placed in one tenant) is the app's to make.
/// </summary>
internal static class CredentialCeiling
{
    // The limits the generated mapping's shapes give each kind (OperationGenerator.SignIn's Callers): a person's shape needs no
    // interface here, since a person's token carries no limit and apps map people to records of their own (the scaffold's).
    private static readonly Dictionary<Caller, (Type[] Required, Type[] Never)> Shapes = new()
    {
        [Caller.Person] = ([], [typeof(IParentDelegatePrincipal)]),
        [Caller.Client] = ([typeof(IScopedPrincipal), typeof(IAccessLimitedPrincipal)], [typeof(IParentDelegatePrincipal)]),
        [Caller.Platform] = ([typeof(IAccessLimitedPrincipal)], [typeof(IParentDelegatePrincipal)]),
        [Caller.Guest] = ([typeof(IGuestPrincipal)], [typeof(IParentDelegatePrincipal)]),
        [Caller.Delegate] = ([typeof(IDelegatePrincipal)], [typeof(IParentDelegatePrincipal)]),
        [Caller.Staff] = ([], [typeof(IMemberPrincipal), typeof(IScopedPrincipal), typeof(IParentScopedPrincipal), typeof(IAccessLimitedPrincipal), typeof(IDelegatePrincipal), typeof(IParentDelegatePrincipal)]),
        [Caller.ParentClient] = ([typeof(IParentScopedPrincipal), typeof(IAccessLimitedPrincipal)], [typeof(IScopedPrincipal), typeof(IMemberPrincipal), typeof(IDelegatePrincipal), typeof(IParentDelegatePrincipal)]),
        [Caller.StaffDelegate] = ([typeof(IStaffDelegatePrincipal)], [typeof(IMemberPrincipal), typeof(IScopedPrincipal), typeof(IParentScopedPrincipal), typeof(IDelegatePrincipal), typeof(IParentDelegatePrincipal)]),
        [Caller.ParentDelegate] = ([typeof(IParentDelegatePrincipal)], [typeof(IScopedPrincipal), typeof(IParentScopedPrincipal), typeof(IDelegatePrincipal), typeof(IStaffDelegatePrincipal)]),
    };

    public static bool Holds(Principal made, EvidenceCapture capture)
    {
        if (capture.Credential is not { } credential || made is AnonymousPrincipal or SystemPrincipal or JobPrincipal || made.Subject != credential.Subject)
        {
            return false;
        }
        var kind = credential.Kind;
        var type = made.GetType();
        var staff = kind is Caller.Staff or Caller.StaffDelegate;
        if (type.GetCustomAttributes(typeof(SignedInAttribute), inherit: false) is [SignedInAttribute { Caller: var marked }] && marked != kind
            || !staff && made is IStaffDelegatePrincipal)
        {
            return false;
        }
        var (required, never) = Shapes[kind];
        if (required.Any(r => !r.IsAssignableFrom(type)) || never.Any(n => n.IsAssignableFrom(type)))
        {
            return false;
        }
        if (kind == Caller.StaffDelegate && (StaffDelegation.Of(made) is not { } bound || bound != credential.Connection))
        {
            return false;
        }
        var claims = capture.Claims();
        var limits = Limits(kind);
        var granted = kind == Caller.StaffDelegate ? credential.Access : CredentialClaims.Access(claims);
        return (!limits.Scope || Same(((IScopedPrincipal)made).ScopeKey, claims, LeveeClaims.Scope))
            && (!limits.Parent || Same((made as IParentScopedPrincipal)?.ParentKey ?? ((IParentDelegatePrincipal)made).ParentKey, claims, LeveeClaims.Parent))
            // A consent at a parent names its parent and its client, each once and not blank, and no partition: never one left empty.
            && (kind != Caller.ParentDelegate || made is IParentDelegatePrincipal { ParentKey: { Length: > 0 } parent, Client: { Length: > 0 } client }
                && !string.IsNullOrWhiteSpace(parent) && !string.IsNullOrWhiteSpace(client)
                && CredentialClaims.Single(claims, LeveeClaims.Parent) == parent && CredentialClaims.Single(claims, LeveeClaims.Client) == client
                && !claims.HasClaim(c => c.Type == LeveeClaims.Scope))
            && (!limits.Client || Same(StaffDelegation.ClientOf(made), claims, LeveeClaims.Client))
            && (kind != Caller.Client || made is not IHeldPrincipal held || Same(held.Holder, claims, LeveeClaims.Holder))
            && (kind != Caller.Client || made is IHeldPrincipal || !claims.HasClaim(c => c.Type == LeveeClaims.Holder))
            && (!limits.Words || ((IAccessLimitedPrincipal)made).Access is { Count: > 0 } words && words.All(granted.Contains))
            // A mapping supplies no sign-in of its own: a record taking one (a `string SessionId`) holds its credential's, and is made
            // only of a credential naming one, unless it's optional (nullable, or defaulted to none) and the credential names none at
            // all (never one named blank or twice), when it holds none.
            && (type.GetProperty("SessionId") is not { } session || session.PropertyType != typeof(string)
                || (credential.Session is { } signedIn ? !string.IsNullOrWhiteSpace(signedIn) && string.Equals((string?)session.GetValue(made), signedIn, StringComparison.Ordinal)
                    : string.IsNullOrWhiteSpace((string?)session.GetValue(made)) && claims.FindFirst(LeveeClaims.SessionId) is null && Optional(type, session)))
            // The sign-in Levee holds a consent to is the one the principal names as a session principal, however it implements it.
            && (made is not ISessionPrincipal named
                || (string.IsNullOrWhiteSpace(named.SessionId) ? credential.Session is null : string.Equals(named.SessionId, credential.Session, StringComparison.Ordinal)));
    }

    private static System.Reflection.NullabilityInfoContext Nullability => new();

    // As the generated mapping judges it: every constructor it could be made by taking a SessionId defaults it to none.
    private static bool Optional(Type type, System.Reflection.PropertyInfo session)
    {
        if (Nullability.Create(session).ReadState == System.Reflection.NullabilityState.Nullable)
        {
            return true;
        }
        var taking = type.GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(c => c.IsPublic || c.IsAssembly || c.IsFamilyOrAssembly)
            .SelectMany(c => c.GetParameters().Where(p => p.Name == "SessionId")).ToList();
        return taking.Count > 0 && taking.All(p => p.ParameterType == typeof(string) && p.HasDefaultValue && string.IsNullOrWhiteSpace(p.DefaultValue as string));
    }

    private static (bool Scope, bool Parent, bool Client, bool Words) Limits(Caller kind) => kind switch
    {
        Caller.Client => (true, false, false, true),
        Caller.Platform => (false, false, false, true),
        Caller.Guest => (true, false, false, false),
        Caller.Delegate => (true, false, true, true),
        Caller.ParentClient => (false, true, false, true),
        Caller.StaffDelegate => (false, false, true, true),
        Caller.ParentDelegate => (false, true, true, true),
        _ => (false, false, false, false),
    };

    // What the record names is what the credential names, ordinally (a key's holder it names none of, empty).
    private static bool Same(string? taken, ClaimsPrincipal claims, string type) =>
        string.Equals(taken ?? "", CredentialClaims.Single(claims, type) ?? "", StringComparison.Ordinal);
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

    /// <summary>The third-party client that acts for <paramref name="principal"/>: a member's delegate's (at a partition or a parent), or a staff delegate's connection's.</summary>
    public static string? ClientOf(Principal principal) =>
        ParentBound.ClientOf(principal) ?? (principal as IDelegatePrincipal)?.Client ?? (principal as IParentDelegatePrincipal)?.Client ?? (principal as IStaffDelegatePrincipal)?.Client
        ?? Of(principal)?.Client;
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
