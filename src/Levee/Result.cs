using System.Diagnostics.CodeAnalysis;

namespace Levee;

/// <summary>The failures every projection maps the same way. A closed set: domain outcomes that aren't failures belong in the result type.</summary>
public enum ErrorKind
{
    Validation,
    NotFound,
    Conflict,
    Unauthenticated,
    Forbidden,
    Unavailable,

    /// <summary>Not a refusal but a bug: the operation threw. Only the dispatcher makes one; the detail stays in its log, under <see cref="Error.Trace"/>.</summary>
    Internal,
}

/// <summary>
/// A failure, made only by its factories: <see cref="ErrorKind.Internal"/> is the dispatcher's alone, for a bug, so no code
/// of an app's can answer one, and a kind outside <see cref="ErrorKind"/> (a number cast to it) isn't one at all.
/// </summary>
public sealed record Error
{
    private Error(ErrorKind kind, string code, string message)
    {
        // Every projection, retry and metric maps a kind: one the closed set doesn't name would be mapped as nothing it is.
        Kind = Enum.IsDefined(kind) ? kind : throw new ArgumentOutOfRangeException(nameof(kind), kind, "An error's kind is one of ErrorKind's.");
        Code = code;
        Message = message;
    }

    /// <summary>How every projection maps it: a status, whether to retry.</summary>
    public ErrorKind Kind { get; }

    /// <summary>
    /// Lowercase and dotted, like an operation's name: what a client branches on. An operation declares the codes it fails
    /// with (<see cref="OperationAttribute.Errors"/>); Levee's own are <see cref="LeveeErrors"/>.
    /// </summary>
    public string Code { get; }

    /// <summary>For a person, never parsed.</summary>
    public string Message { get; init; }

    /// <summary>A validation error's detail: what's wrong with each field, by its path in the input (<c>$.lines[2].amount</c>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Fields { get; init; }

    /// <summary>When an <see cref="ErrorKind.Unavailable"/> call may be tried again, if the cause says (a vendor's rate limit).</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>The trace the failure was logged under: what a caller quotes to find it.</summary>
    public string? Trace { get; init; }

    /// <summary>The same call, unchanged, may succeed later: a client may retry it, and a job is retried.</summary>
    public bool Transient => Kind is ErrorKind.Unavailable || (Kind is ErrorKind.Internal && !_repeats);

    /// <summary>A bug the same call meets every time (<see cref="RepeatedBugException"/>): internal, and never worth trying again.</summary>
    private bool _repeats;

    /// <summary>A failure of <paramref name="kind"/>, chosen at run time (mapping a vendor's status, say). Never <see cref="ErrorKind.Internal"/>.</summary>
    public static Error Of(ErrorKind kind, string code, string message) => kind == ErrorKind.Internal
        ? throw new ArgumentException("Internal is the dispatcher's, for a bug: return the failure the caller should see.", nameof(kind))
        : new(kind, code, message);

    public static Error Validation(string code, string message) => new(ErrorKind.Validation, code, message);

    public static Error Validation(string code, string message, IReadOnlyDictionary<string, IReadOnlyList<string>> fields) =>
        new(ErrorKind.Validation, code, message) { Fields = fields };

    public static Error NotFound(string code, string message) => new(ErrorKind.NotFound, code, message);
    public static Error Conflict(string code, string message) => new(ErrorKind.Conflict, code, message);
    public static Error Unauthenticated(string message) => new(ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated, message);
    public static Error Forbidden(string code, string message) => new(ErrorKind.Forbidden, code, message);
    public static Error Unavailable(string code, string message) => new(ErrorKind.Unavailable, code, message);

    public static Error Unavailable(string code, string message, TimeSpan retryAfter) =>
        new(ErrorKind.Unavailable, code, message) { RetryAfter = retryAfter };

    internal static Error Internal(string trace, bool repeats = false) =>
        new(ErrorKind.Internal, LeveeErrors.Internal, $"Something went wrong on our side. Quote {trace} to find it.") { Trace = trace, _repeats = repeats };

    /// <summary>The failure a projection answered, as the client reads it back: the same kind, code, fields and trace.</summary>
    internal static Error FromProblem(ProblemView problem, TimeSpan? retryAfter) =>
        new(problem.Kind, problem.Code, problem.Detail)
        {
            Fields = problem.Errors, RetryAfter = retryAfter, Trace = problem.Trace, _repeats = problem.Kind == ErrorKind.Internal && !problem.Transient,
        };

    /// <summary>This failure under another code: its kind, message, fields, trace and wait kept.</summary>
    internal Error Renamed(string code) => new(Kind, code, Message) { Fields = Fields, RetryAfter = RetryAfter, Trace = Trace, _repeats = _repeats };

    internal static Error Uninitialized { get; } =
        new(ErrorKind.Internal, LeveeErrors.Internal, "A Result was used without being given a value or an error.");

    /// <summary>Input that isn't the operation's wire shape, with the field it broke on.</summary>
    public static Error InvalidInput(System.Text.Json.JsonException exception, string? operation = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Validation(LeveeErrors.InvalidInput, operation is null ? exception.Message : $"{operation}: {exception.Message}",
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [exception.Path ?? "$"] = [exception.Message] });
    }
}

/// <summary>The codes Levee fails with itself. Any operation may fail with these, besides those it declares.</summary>
public static class LeveeErrors
{
    /// <summary>The operation threw: a bug, logged under the error's trace.</summary>
    [LeveeCode(ErrorKind.Internal)]
    public const string Internal = "internal";

    /// <summary>The call has no caller the platform can confirm: no credentials, or ones it doesn't accept.</summary>
    [LeveeCode(ErrorKind.Unauthenticated)]
    public const string Unauthenticated = "unauthenticated";

    /// <summary>No operation of that name is in the catalog, or none a client may call.</summary>
    [LeveeCode(ErrorKind.NotFound)]
    public const string UnknownOperation = "operation.unknown";

    /// <summary>The input couldn't be read as the operation's (malformed, a member missing or mistyped) or its own validation refused it; the error's fields say where.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidInput = "input.invalid";

    /// <summary>The operation is a subscription, sent as if it answered once: subscribe to it.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string Streams = "operation.streams";

    /// <summary>The operation answers once, subscribed to as if it streamed: send it.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string AnswersOnce = "operation.answers_once";

    /// <summary>An input-scoped operation's scope key is missing or blank.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string ScopeMissing = "scope.missing";

    /// <summary>The operation declares no scope, or more than one: its contract is wrong (LEVEE106).</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ScopeUndeclared = "scope.undeclared";

    /// <summary>The caller cancelled before the operation ended: it was rolled back. What <see cref="IOperationOutcome"/> is told.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Cancelled = "operation.cancelled";

    /// <summary>A caller-scoped operation's caller carries no scope.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string CallerUnscoped = "scope.caller";

    /// <summary>A generated handler that hasn't been written yet.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string NotImplemented = "not_implemented";

    /// <summary>
    /// A caller held to a parent (<see cref="IParentScopedPrincipal"/>) sent work to a partition that isn't under its parent as
    /// the unit of work opened (another's, moved since, or one with none), or ran where no parent holds it: nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ParentElsewhere = "scope.parent";

    /// <summary>
    /// A member (<see cref="IMemberPrincipal"/>) sent work to a partition it holds no membership of, as the unit of work opened:
    /// nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string NotAMember = "scope.member";

    /// <summary>
    /// A guest (<see cref="IGuestPrincipal"/>) sent work to a partition that isn't its own, or across every scope: nothing was
    /// read. A guest reaches its own partition and what's in no one's, whatever the access policy grants.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string GuestElsewhere = "scope.guest";

    /// <summary>A member's role in the partition doesn't grant the operation's access (<c>LeveeOptions.Membership</c>): nothing was read.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string RoleRefused = "scope.role";

    /// <summary>
    /// A membership change would leave the partition with no holder of its top role (the first <c>LeveeOptions.Membership</c>
    /// declares): nothing was written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string LastOwner = "scope.last_owner";

    /// <summary>
    /// A person sent a founding write (<c>Joins = Join.Found</c>) for a partition that has a member already, or in which a write
    /// was audited: the key is taken. Nothing was read or written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Taken = "scope.taken";

    /// <summary>
    /// A person sent a write that accepts an invitation (<c>Joins = Join.Invited</c>) to a partition where no pending invitation
    /// names one of their verified addresses (none was sent, or it expired, was revoked, declined or accepted). Nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string Uninvited = "scope.uninvited";

    /// <summary>
    /// The caller's credential (an API key, a registered client) wasn't issued the operation's access word: nothing was read,
    /// whatever the access policy grants.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccessNotGranted = "access.not_granted";

    /// <summary>A key was to be issued an access word its issuer doesn't hold (a member's role here, a key's own access): nothing was issued.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccessBeyondIssuer = "access.beyond_issuer";

    /// <summary>A key was to be issued an access word no operation in the catalog declares, or none at all: nothing was issued.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string AccessUnknown = "access.unknown";

    /// <summary>A write through a read-only unit of work: the contract or the handler is wrong.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string UndeclaredWrite = "effects.undeclared";

    /// <summary>A write outside the unit of work's scope.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ScopeViolation = "scope.violation";

    /// <summary>The store refused a duplicate: what a repeated <see cref="Idempotency.Conflicts"/> write gets.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Conflict = "conflict";

    /// <summary>The store refused the change by one of its rules (a check, a foreign key, a trigger): repeating it can't help.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ConstraintViolation = "store.constraint";

    /// <summary>Concurrent transactions collided (a serialization failure, a deadlock): try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Contention = "store.contention";

    /// <summary>The store couldn't be reached, or timed out: try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string StoreUnavailable = "store.unavailable";

    /// <summary>A stream's caller couldn't be confirmed as it was rechecked (an identity lookup that failed or timed out): open it again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string CallerUnconfirmed = "caller.unconfirmed";

    /// <summary>
    /// An update or delete found no row to change: another write changed it first (a concurrency token), or it isn't the
    /// operation's scope's (row-level security hides it). Nothing was written; repeating it as it is can't help.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Stale = "store.stale";

    /// <summary>
    /// The store refused a value as its column's type: invalid text for the type (a scope key that isn't the policy's uuid),
    /// out of range, too long, a malformed date. The rest of SQL's data exceptions are the query's own bug.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidValue = "store.invalid_value";

    /// <summary>A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Unreachable = "platform.unreachable";

    /// <summary>
    /// A vendor couldn't be reached, never had the request whole (408), failed (5xx), or didn't answer in time: try again, after
    /// the error's <see cref="Error.RetryAfter"/> when the vendor said. Every action of a vendor's is safe to send again, by
    /// nature or by its key.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderUnavailable = "provider.unavailable";

    /// <summary>A vendor's rate limit refused the call (429): try again after the error's <see cref="Error.RetryAfter"/>, when it said.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderRateLimited = "provider.rate_limited";

    /// <summary>A vendor answered outside its contract (a status its action doesn't read, a body that isn't its record): repeating it can't help.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ProviderUnexpectedResponse = "provider.unexpected_response";

    /// <summary>
    /// A vendor refused the credential the call was sent with (a key revoked, a client disabled, a token refused again after
    /// it was had afresh): repeating it can't help until the connection's credential is fixed, which is the platform's to do.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderCredentialRefused = "provider.credential_refused";

    /// <summary>
    /// The connection's sealed credential doesn't open under its own row (copied, altered, its key gone from the ring), or
    /// lacks or can't carry a member the send puts on the wire: nothing was sent, and nothing helps until the tenant enters it again.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderCredentialUnreadable = "provider.credential_unreadable";

    /// <summary>
    /// The key ring couldn't reach the key the connection's sealed credential is sealed under (its store, or the KMS
    /// protecting it, didn't answer): nothing was sent, and the call may be tried again once the ring's store answers.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderCredentialUnavailable = "provider.credential_unavailable";

    /// <summary>
    /// A URL taken as a tenant's endpoint (<c>TenantEndpoint.Of(url)</c>) isn't one the platform sends to: not https, user
    /// info or a fragment in it, or an IP literal a tenant may not reach. The tenant gives another.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string ProviderEndpointRefused = "provider.endpoint_refused";

    /// <summary>
    /// A tenant's endpoint resolved, as the send connected, to an address a tenant may not reach (loopback, private,
    /// link-local, the cloud's metadata): nothing was sent, and repeating it can't help until the tenant's endpoint points
    /// elsewhere.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderDestinationRefused = "provider.destination_refused";

    /// <summary>
    /// A job's deadline (<c>JobOptions.Deadline</c>) passed: the job isn't run, and nothing more of it that changes a vendor is
    /// handed to one. Repeating it can't help.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string JobDeadlinePassed = "job.deadline_passed";

    /// <summary>Another run holds the effect's key: try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string EffectInFlight = "effect.in_flight";

    /// <summary>May have acted, unseen: a discard or an operator settles it.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string EffectMayHaveActed = "effect.may_have_acted";

    /// <summary>
    /// A vendor's delivery whose processing read something that decides what it does next (where a text is routed) and
    /// found it not decided yet (no project takes the conversation): it's tried again later, and nothing is recorded.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string InboundUndecided = "inbound.undecided";

    /// <summary>A vendor's delivery whose payload couldn't be read as its source's record, or named no event: kept, and not processed.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InboundUnreadable = "inbound.unreadable";

    /// <summary>
    /// A vendor's delivery whose connection is gone, or isn't bound as it was when the delivery was accepted (reassigned,
    /// moved to another scope): it isn't processed as whoever holds the connection now.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string InboundBindingChanged = "inbound.binding_changed";

    /// <summary>
    /// A vendor's delivery bound to the platform, handed to a partition after it wrote at the platform's level, or to another
    /// partition than an earlier attempt handed it to: a delivery is handed to one partition, once, so it ends refused.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string InboundHandedElsewhere = "inbound.handed_elsewhere";

    /// <summary>A vendor's delivery whose attempts were spent on failures that may pass: kept, and replayable.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string InboundAttemptsSpent = "inbound.attempts_spent";

    /// <summary>An idempotency key that isn't one (empty, longer than 255 characters, or holding a control character), or any key an anonymous caller sends: a key is held by a caller who signs in.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidIdempotencyKey = "idempotency.invalid_key";

    /// <summary>The idempotency key was sent before with other input: a key names one request.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string IdempotencyMismatch = "idempotency.mismatch";

    /// <summary>The request with this idempotency key was done already, and its result isn't kept: it carries a secret, shown once.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string IdempotencyReplayed = "idempotency.replayed";

    /// <summary>A web refused a request that isn't a GET without its page's antiforgery token, or with one no longer valid (a sign-in since): reload the page.</summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string AntiforgeryInvalid = "antiforgery.invalid";

    /// <summary>
    /// A web ended a live page's stream because the browser's caller isn't the one the page was opened as: signed out, or
    /// signed in as someone else since. The page loads again as whoever is signed in now.
    /// </summary>
    [LeveeCode(ErrorKind.Unauthenticated, Web = true)]
    public const string CallerChanged = "live.caller_changed";

    /// <summary>The person asked to approve a device's sign-in denied it: the device isn't signed in.</summary>
    [LeveeCode(ErrorKind.Forbidden, Client = true)]
    public const string DeviceDenied = "device.denied";

    /// <summary>A device's sign-in code expired before the person answered it: start the sign-in again.</summary>
    [LeveeCode(ErrorKind.Unauthenticated, Client = true)]
    public const string DeviceExpired = "device.expired";

    /// <summary>
    /// The operation's <see cref="QuotaAttribute"/> is spent for this window: try again after the error's <see cref="Error.RetryAfter"/>,
    /// when the window ends. Answered 429 over HTTP: the caller's own rate, not the platform down.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Status = 429)]
    public const string QuotaExceeded = "quota.exceeded";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Internal, Unauthenticated, UnknownOperation, InvalidInput, Streams, AnswersOnce, ScopeMissing, ScopeUndeclared, CallerUnscoped, ParentElsewhere, NotAMember, GuestElsewhere, RoleRefused, LastOwner, Taken, Uninvited, AccessNotGranted, AccessBeyondIssuer, AccessUnknown, Cancelled, NotImplemented,
        UndeclaredWrite, ScopeViolation, Conflict, ConstraintViolation, Contention, StoreUnavailable, Stale, InvalidValue, CallerUnconfirmed,
        InvalidIdempotencyKey, IdempotencyMismatch, IdempotencyReplayed, Unreachable, ProviderUnavailable, ProviderRateLimited, ProviderUnexpectedResponse,
        ProviderCredentialRefused, ProviderCredentialUnreadable, ProviderCredentialUnavailable, ProviderEndpointRefused, ProviderDestinationRefused, JobDeadlinePassed, EffectInFlight, EffectMayHaveActed, InboundUndecided, InboundUnreadable, InboundBindingChanged, InboundHandedElsewhere, InboundAttemptsSpent,
        QuotaExceeded,
    };
}

/// <summary>The kind a code of Levee's own always fails as, so the page that lists them is read from the code that raises them.</summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
internal sealed class LeveeCodeAttribute(ErrorKind kind) : Attribute
{
    public ErrorKind Kind { get; } = kind;

    /// <summary>
    /// A web answers it, never an operation: it stays out of <see cref="LeveeErrors.All"/>, so no operation counts as
    /// declaring it and no catalog lists it.
    /// </summary>
    public bool Web { get; init; }

    /// <summary>
    /// <c>Levee.Client</c> answers it to its own caller (a device signing in), never an operation: it stays out of
    /// <see cref="LeveeErrors.All"/> as a web's own do.
    /// </summary>
    public bool Client { get; init; }

    /// <summary>The HTTP status it's answered with where its kind's isn't the one a client reads it by (a 429); 0 for its kind's.</summary>
    public int Status { get; init; }
}

public readonly record struct Unit
{
    public static readonly Unit Value;
}

[SuppressMessage("Design", "CA1000", Justification = "Factory members on the generic result are its construction API.")]
public readonly struct Result<T>
{

    private readonly T? _value;
    private readonly Error? _error;
    private readonly bool _ok;

    private Result(T value)
    {
        _value = value;
        _error = null;
        _ok = true;
    }

    private Result(Error error)
    {
        _value = default;
        _error = error;
        _ok = false;
    }

    // default(Result<T>) is neither a value nor a failure anyone returned: it reads as a failure, never as a success, and the
    // dispatcher answers it as the bug it is.
    public Error? Error => _ok ? null : _error ?? Error.Uninitialized;

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => _ok;

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException($"Result failed: {Error.Code}: {Error.Message}");

    public static Result<T> Success(T value) => new(value);
    public static Result<T> Failure(Error error) => new(error);

    [SuppressMessage("Usage", "CA2225", Justification = "Success and Failure are the named alternates.")]
    public static implicit operator Result<T>(T value) => new(value);

    [SuppressMessage("Usage", "CA2225", Justification = "Success and Failure are the named alternates.")]
    public static implicit operator Result<T>(Error error) => new(error);

    public Result<TOut> Map<TOut>(Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return IsSuccess ? map(Value) : Error;
    }

    public Result<TOut> Bind<TOut>(Func<T, Result<TOut>> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return IsSuccess ? next(Value) : Error;
    }
}

/// <summary>
/// A bug the same call meets every time it's made (an aggregate loaded in part, a child attached by hand): answered
/// <see cref="ErrorKind.Internal"/> and not transient, so no client or job tries it again unchanged.
/// </summary>
internal sealed class RepeatedBugException(string message) : InvalidOperationException(message)
{
    /// <summary>On an exception's <see cref="Exception.Data"/>: a store's refusal that's such a bug (a write past the one aggregate an operation is held to).</summary>
    public const string Marker = "levee.repeats";

    public static bool In(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is RepeatedBugException || e.Data.Contains(Marker))
            {
                return true;
            }
        }
        return false;
    }
}
