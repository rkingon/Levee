namespace Levee;

/// <summary>
/// Who an operation runs as. Established by the host (a key, a session, a job), never by the caller's input. Apps derive
/// their own principals; their <see cref="IAccessPolicy"/> knows them.
/// </summary>
public abstract record Principal(string Subject)
{
    /// <summary>Who it is, as the audit keeps it: never blank, and an opaque id (a token's <c>sub</c>), never an email or a name.</summary>
    public string Subject { get; init => field = Named(value); } = Named(Subject);

    // Refused as it's made, so no principal the audit could record as no one exists, however the host built it.
    private static string Named(string subject) => string.IsNullOrWhiteSpace(subject)
        ? throw new BlankSubjectException(PrincipalChecks.BlankSubject.Format(subject is null ? "null" : $"\"{subject}\""))
        : subject;

    /// <summary>
    /// Who the subject is, as the audit and product events record it: a person by default; an app's operator principal
    /// overrides it with <see cref="SubjectKind.Operator"/>, so what they do isn't counted as a customer's.
    /// </summary>
    public virtual SubjectKind Kind => SubjectKind.User;

    /// <summary>
    /// How the host established it, as the audit and product events record it; null when the app doesn't say. Never the
    /// credential itself. A job's is its enqueuer's, kept with the job, whatever principal it runs as.
    /// </summary>
    public virtual CredentialKind? Credential => null;
}

/// <summary>
/// How a caller proved who it is, as Levee records it: a closed set, so what's recorded means the same in every app and every
/// release. Four, as they differ in what an analyst asks of them: no proof at all; a person's interactive session (a cookie
/// the host can revoke); a key issued to a client or a tenant (long-lived, a machine's); a token minted by an identity
/// provider or a link (a bearer's, short-lived, scoped). The platform acting on its own presents none.
/// </summary>
public enum CredentialKind
{
    None,
    Session,
    ApiKey,
    Token,
}

/// <summary>Who a principal's subject is, for what's recorded of it: a person, no one, the platform, or the platform's operators.</summary>
public enum SubjectKind
{
    User,
    Anonymous,
    System,

    /// <summary>The platform's own operators, acting on a customer's behalf (support, an admin tool): declared by the app's principal.</summary>
    Operator,
}

internal static class PrincipalChecks
{
    public static readonly RunTimeCheck BlankSubject = new("Security",
        "A principal was made with the subject {0}, so the audit would record what it wrote as no one's, and every caller "
        + "without one as the same caller. Fix: resolve a non-blank subject where the Host authenticates the caller, an "
        + "opaque id that names no one (the token's sub, an API key's id), never an email or a name; a caller with none is "
        + "answered as no one (return null: 401).");
}

/// <summary>
/// A principal made with a blank subject: the host's own bug, answered <c>internal</c> with the fix in its log, never as a
/// caller to sign in again or retry.
/// </summary>
internal sealed class BlankSubjectException(string message) : ArgumentException(message)
{
    /// <summary>What a projection answers when the host's principal is refused, under the trace it logs it with.</summary>
    public static Error Answer(out string trace)
    {
        trace = System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? System.Diagnostics.ActivityTraceId.CreateRandom().ToHexString();
        // Every call the Host makes so meets it again: a client or a job that retried would only repeat it.
        return Error.Internal(trace, repeats: true);
    }
}

/// <summary>
/// A caller with no credentials, for what anyone may do (a customer's shared link, a sign-in). The access policy decides
/// what that is, within what's in no one's scope (<c>Unscoped</c>); an operation that runs in its caller's own scope, or
/// across every scope, answers it <see cref="ErrorKind.Unauthenticated"/>, since what it lacks is credentials, not permission.
/// </summary>
public sealed record AnonymousPrincipal() : Principal("anonymous")
{
    public override SubjectKind Kind => SubjectKind.Anonymous;

    public override CredentialKind? Credential => CredentialKind.None;
}

/// <summary>The platform acting on its own behalf: bootstrapping, periodic work. The access policy still decides what it may do.</summary>
public sealed record SystemPrincipal(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.System;

    public override CredentialKind? Credential => CredentialKind.None;
}

/// <summary>
/// A job, running for whoever enqueued it: <see cref="Principal.Subject"/> is theirs, so the audit names them, and
/// <see cref="System"/> says whether that was the platform itself. The enqueue was authorized as them; the access policy
/// decides again what the job may do now.
/// </summary>
/// <param name="Subject">Whoever enqueued it.</param>
/// <param name="System">Whether that was the platform itself.</param>
/// <param name="Scope">The scope of the principal that enqueued it, when it carried one: a caller-scoped operation runs there.</param>
public sealed record JobPrincipal(string Subject, bool System, string? Scope = null) : Principal(Subject), IScopedPrincipal, IHeldPrincipal
{
    public override SubjectKind Kind => System ? SubjectKind.System : SubjectKind.User;

    /// <summary>
    /// Whether whoever enqueued it was a member (<see cref="IMemberPrincipal"/>): restored as the app's member principal, its
    /// run is held to their membership as it is now; restored as anything else, it doesn't run.
    /// </summary>
    public bool Member { get; init; }

    /// <summary>
    /// The access words whoever enqueued it was limited to (an API key, a registered client), null when nothing limited them:
    /// its run is held to them, and restored as a principal without them, or with more, it doesn't run.
    /// </summary>
    public IReadOnlySet<string>? Access { get; init; }

    /// <summary>
    /// Whether whoever enqueued it was a guest (<see cref="IGuestPrincipal"/>): its run is held to the guest's own partition, as
    /// the guest was, whoever the guest has become since.
    /// </summary>
    public bool Guest { get; init; }

    /// <summary>
    /// The holder its work is held to inside <see cref="Scope"/> (<see cref="IHeldPrincipal"/>): an operation's job, its enqueuer's;
    /// a process, the one it was started holding. Blank for none, as every job queued before 0.17 is. Restored as a principal
    /// holding any other, it doesn't run.
    /// </summary>
    public string Holder { get; init; } = "";

    string IScopedPrincipal.ScopeKey => Scope ?? "";
}

/// <summary>
/// A principal bound to one scope by its credentials (an API key issued to a tenant): an operation declared
/// <see cref="OperationAttribute.CallerScoped"/> runs in it, so the input needn't, and can't, name another.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key, an OAuth client)",
    Shape = "An IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another.",
    Index = "an `IScopedPrincipal`, its operations `CallerScoped = true`",
    Doc = "LEVEE106")]
public interface IScopedPrincipal
{
    string ScopeKey { get; }
}

/// <summary>
/// A principal that names the sign-in it came from: the identity provider's session (OpenID Connect's <c>sid</c>), one for each
/// time its person signed in, the same across its refreshes. What a principal mapper makes from the authenticated session,
/// whichever provider signed it in; the record Levee's sign-in generates takes it as <c>string SessionId</c>, and implements
/// this where the app declares it so. Levee holds to it what's begun in one sign-in and finished in the same, a person's
/// consent for a holder (<see cref="Holders.Consent"/>) among them, which refuses a caller that names none.
/// </summary>
public interface ISessionPrincipal
{
    /// <summary>The sign-in's id, opaque to Levee and compared exactly; blank names none.</summary>
    string SessionId { get; }
}

/// <summary>
/// A principal that is one holder inside its scope (an app's agent, a source), by its credentials: an
/// <see cref="IScopedPrincipal"/> too, it runs only in its own scope's key, or in no one's, and there the database shows it its
/// own held rows and every unheld one, never a sibling holder's (<see cref="WorkScope.Holder"/>). Never across every scope,
/// at a parent's level, or in an operation reaching every holder (<see cref="Holders.Any"/>), whatever the policy grants.
/// </summary>
[Brief("Rows and credentials of one agent (a source, a connection) inside a project, kept from its siblings",
    Shape = "The holder's table under migrationBuilder.EnableScopeHolderIsolation(table, \"<YourHolderColumn>\") after its scope's isolation (or HasScopeHolderIsolation on its mapping); its caller an IScopedPrincipal and IHeldPrincipal, Holder from authentication (\"agent:<id>\"); what manages every holder's rows [Operation(..., Holders = Holders.Any)]; the platform's own work for one holder an Internal = true operation whose input is an IHeldOperation (HolderKey; null or empty names none, whoever sends it). Never a holder filter in a handler, nor the holder in the scope key.",
    Index = "an `IHeldPrincipal`, each held table under `EnableScopeHolderIsolation`",
    Doc = "docs/postgres.md#A holder inside a scope")]
public interface IHeldPrincipal : IScopedPrincipal
{
    /// <summary>The holder, opaque to Levee (<c>agent:42</c>), compared exactly with the holder column's text; blank holds none.</summary>
    string Holder { get; }
}

/// <summary>
/// A principal held to a parent by its credentials (a webhook authenticated for an organization's vendor connection): it
/// may run an operation in a partition under that parent, which the database holds as the unit of work opens, refusing
/// any other partition with <see cref="LeveeErrors.ParentElsewhere"/> before anything is read; and a read at the parent's
/// level (<see cref="ScopeLevel.Parent"/>). It never runs across every scope, enqueues a job, starts a process or opens a
/// subscription.
/// </summary>
[Brief("A parent's caller (an organization's webhook) handing work to one of its partitions",
    Shape = "An IParentScopedPrincipal (ParentKey from authentication, never the input), made where the app authenticates: held to partitions under that parent, its routing read an [Operation(..., Level = ScopeLevel.Parent)], IPartitionClaims deduping and routing across them.",
    Index = "an `IParentScopedPrincipal`, its routing read `Level = ScopeLevel.Parent`, `IPartitionClaims`",
    Doc = "docs/security.md#Work handed from a parent to one of its partitions")]
public interface IParentScopedPrincipal
{
    /// <summary>The parent, as the database's parent column reads as text (an organization's id).</summary>
    string ParentKey { get; }
}

/// <summary>
/// A person signed in through the identity provider, whose scopes are their memberships: who belongs where is the scope's
/// (<see cref="IMemberships"/>), never a claim the token carries. A partition's operation runs only for a member of that
/// partition one of whose roles grants its access (<c>LeveeOptions.Membership</c>), which the database holds as the unit of work
/// opens; the scope is the input's (<see cref="IScopedOperation"/>), as for any caller.
/// </summary>
[Brief("Who may do what",
    Shape = "An IMemberPrincipal (the token's sub alone), roles declared once, LeveeOptions.Membership(m => m.Role(\"owner\", \"owner\", \"member\").Role(\"member\", \"member\")): the database admits only members one of whose roles grants the access. No IAdmission of the app's.",
    Index = "an `IMemberPrincipal`, its roles in `LeveeOptions.Membership`",
    Doc = "docs/security.md#A subject in many scopes")]
public interface IMemberPrincipal;

/// <summary>
/// Who the jobs a principal enqueues run as: what a job stores, and what the unit of work tells the database, so its row
/// can name no one else.
/// </summary>
internal readonly record struct Enqueuer(string Subject, bool System, string? Scope, string? Holder = null)
{
    public static Enqueuer Of(Principal principal) => principal switch
    {
        JobPrincipal job => new(job.Subject, job.System, string.IsNullOrWhiteSpace(job.Scope) ? null : job.Scope, Dispatcher.HeldBy(job)),
        SystemPrincipal platform => new(platform.Subject, true, null),
        IScopedPrincipal scoped => new(principal.Subject, false, string.IsNullOrWhiteSpace(scoped.ScopeKey) ? null : scoped.ScopeKey, Dispatcher.HeldBy(principal)),
        _ => new(principal.Subject, false, null, Dispatcher.HeldBy(principal)),
    };
}

/// <summary>
/// A guest signed in by the identity provider before it verified who it is: held to a partition of its own, its subject
/// (<see cref="IScopedPrincipal.ScopeKey"/>). The dispatcher refuses it any other partition and every scope at once
/// (<see cref="LeveeErrors.GuestElsewhere"/>), whatever the access policy grants; verifying moves what it made to a member.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "A [SignedIn(Caller.Guest)] record; " + HostComposition.Head + "o.SignIn.Guests(p => new <YourKeepGuestWork>(p.Partition, p.Member)))), its operation an internal, idempotent write granting the member (IMemberships.GrantAsync); a web links its /guest?returnUrl= (o.Paths.Guest).",
    Index = "a guest: `o.SignIn.Guests(...)`",
    Doc = "docs/sign-in.md#Guests")]
public interface IGuestPrincipal : IScopedPrincipal;

/// <summary>
/// A third-party client acting for a member who consented to it: the member's subject, held to the one partition they chose
/// (<see cref="IScopedPrincipal.ScopeKey"/>) and the access words they consented to (<see cref="IAccessLimitedPrincipal.Access"/>),
/// and still to their membership there. <see cref="Client"/> is the client's id, which the audit keeps beside the member.
/// </summary>
public interface IDelegatePrincipal : IMemberPrincipal, IScopedPrincipal, IAccessLimitedPrincipal
{
    string Client { get; }
}

/// <summary>
/// A third-party client acting for a member who consented to it at a parent (an organization): the member's subject, in every
/// partition under <see cref="ParentKey"/> and at its own level, held on every call, in that call's own unit of work, to their
/// membership of that parent as it is then (a membership of the partition's own never stands in for it), to the partition's
/// parent as it is then, to their roles there and to the access words they consented to
/// (<see cref="IAccessLimitedPrincipal.Access"/>). Not an <see cref="IScopedPrincipal"/>: it names the partition in each call's
/// input; not an <see cref="IParentScopedPrincipal"/>: it reads nothing by its credential alone. <see cref="Client"/> is the
/// client's id, which the audit keeps beside the member.
/// </summary>
[Brief("A third-party MCP client a member connects once to a whole organization",
    Shape = HostComposition.Head + "o.ThirdPartyClients(t => t.ParentConnections().ParentNames(org => new <YourNameOrganization>(org))))); [SignedIn(Caller.ParentDelegate)] record (string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal; an organization-level read of its projects ([Operation(..., Level = ScopeLevel.Parent)]) so a client can name the project each call is for.",
    Index = "`t.ParentConnections()`, a `[SignedIn(Caller.ParentDelegate)]` record",
    Doc = "docs/sign-in.md#A whole organization")]
public interface IParentDelegatePrincipal : IMemberPrincipal, IAccessLimitedPrincipal
{
    /// <summary>The parent the member consented at, as the database's parent column reads as text (an organization's id).</summary>
    string ParentKey { get; }

    string Client { get; }
}

/// <summary>
/// Who is held to its own partition, its subject, whatever the policy grants: a guest, and the work a guest enqueued or
/// started (a process's steps run in the scope it was started in, a subscope of the partition included).
/// </summary>
internal static class Guests
{
    public static bool Confined(Principal principal) => principal is IGuestPrincipal or JobPrincipal { Guest: true };
}
