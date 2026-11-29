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
