namespace Levee;

/// <summary>
/// Who an operation runs as. Established by the host (a key, a session, a job), never by the caller's input. Apps derive
/// their own principals; their <see cref="IAccessPolicy"/> knows them.
/// </summary>
public abstract record Principal(string Subject)
{
    /// <summary>
    /// Who the subject is, as the audit and product events record it: a person by default; an app's staff principal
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

/// <summary>Who a principal's subject is, for what's recorded of it: a person, no one, the platform, or the platform's staff.</summary>
public enum SubjectKind
{
    User,
    Anonymous,
    System,

    /// <summary>The platform's own staff, acting on a customer's behalf (support, an admin tool): declared by the app's principal.</summary>
    Operator,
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
public sealed record JobPrincipal(string Subject, bool System, string? Scope = null) : Principal(Subject), IScopedPrincipal
{
    public override SubjectKind Kind => System ? SubjectKind.System : SubjectKind.User;

    string IScopedPrincipal.ScopeKey => Scope ?? "";
}

/// <summary>
/// A principal bound to one scope by its credentials (an API key issued to a tenant): an operation declared
/// <see cref="OperationAttribute.CallerScoped"/> runs in it, so the input needn't, and can't, name another.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key issued to it)",
    Shape = "A principal that is an IScopedPrincipal, made where the app authenticates, and operations declared CallerScoped = true: they run in its scope, so the input can't name another.",
    Index = "an `IScopedPrincipal`, its operations `CallerScoped = true`",
    Doc = "LEVEE106")]
public interface IScopedPrincipal
{
    string ScopeKey { get; }
}

/// <summary>
/// Who the jobs a principal enqueues run as: what a job stores, and what the unit of work tells the database, so its row
/// can name no one else.
/// </summary>
internal readonly record struct Enqueuer(string Subject, bool System, string? Scope)
{
    public static Enqueuer Of(Principal principal) => principal switch
    {
        JobPrincipal job => new(job.Subject, job.System, string.IsNullOrWhiteSpace(job.Scope) ? null : job.Scope),
        SystemPrincipal platform => new(platform.Subject, true, null),
        IScopedPrincipal scoped => new(principal.Subject, false, string.IsNullOrWhiteSpace(scoped.ScopeKey) ? null : scoped.ScopeKey),
        _ => new(principal.Subject, false, null),
    };
}
