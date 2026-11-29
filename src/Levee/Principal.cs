namespace Levee;

/// <summary>
/// Who an operation runs as. Established by the host (a key, a session, a job), never by the caller's input. Apps derive
/// their own principals; their <see cref="IAccessPolicy"/> knows them.
/// </summary>
public abstract record Principal(string Subject);

/// <summary>
/// A caller with no credentials, for what anyone may do (a customer's shared link, a sign-in). The access policy decides
/// what that is, within what's in no one's scope (<c>Unscoped</c>); an operation that runs in its caller's own scope, or
/// across every scope, answers it <see cref="ErrorKind.Unauthenticated"/>, since what it lacks is credentials, not permission.
/// </summary>
public sealed record AnonymousPrincipal() : Principal("anonymous");

/// <summary>The platform acting on its own behalf: bootstrapping, periodic work. The access policy still decides what it may do.</summary>
public sealed record SystemPrincipal(string Subject) : Principal(Subject);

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
