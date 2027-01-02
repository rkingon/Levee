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

    /// <summary>The call another Levee platform answered with this failure (<c>billing invoices.raise</c>), so its code is that platform's; null for any other.</summary>
    internal string? SaidBy { get; init; }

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

    /// <summary>
    /// A platform's failure answer, read back as Levee.Client reads it, for a sender of the app's own (a remote MCP server's
    /// <c>Send</c> and <c>List</c>): a problem (<c>application/problem+json</c>) agreeing with the response's status is the
    /// platform's error, <see cref="ErrorKind.Internal"/> and its trace included; anything else (a proxy's page, a body that
    /// breaks off or runs past 1 MiB, the most taken to parse, a problem that disagrees with its status) is <see cref="LeveeErrors.Unreachable"/>, an <see cref="ErrorKind.Unavailable"/> failure,
    /// but for a 401 or 403 with no body, a credential refused before any operation read it: <see cref="LeveeErrors.Unauthenticated"/>,
    /// or <see cref="LeveeErrors.AccessNotGranted"/>. Each keeps the response's <c>Retry-After</c>. A success has no failure to read, and is refused.
    /// </summary>
    public static Task<Error> FromResponseAsync(HttpResponseMessage response, CancellationToken ct) => ProblemResponse.ReadAsync(response, TimeProvider.System, ct);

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

    /// <summary>No credentials, or ones the platform doesn't accept.</summary>
    [LeveeCode(ErrorKind.Unauthenticated)]
    public const string Unauthenticated = "unauthenticated";

    /// <summary>No such operation in the catalog, or none a client may call.</summary>
    [LeveeCode(ErrorKind.NotFound)]
    public const string UnknownOperation = "operation.unknown";

    /// <summary>Input malformed, mistyped or missing a member, or refused by its validation; the error's fields say where.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidInput = "input.invalid";

    /// <summary>A subscription, sent: subscribe to it.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string Streams = "operation.streams";

    /// <summary>An operation that answers once, subscribed to: send it.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string AnswersOnce = "operation.answers_once";

    /// <summary>An input-scoped operation's scope key is missing or blank.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string ScopeMissing = "scope.missing";

    /// <summary>No scope declared, or several: the contract is wrong (LEVEE106).</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ScopeUndeclared = "scope.undeclared";

    /// <summary>The caller cancelled before the end: rolled back. What <see cref="IOperationOutcome"/> is told.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Cancelled = "operation.cancelled";

    /// <summary>A caller-scoped operation's caller carries no scope.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string CallerUnscoped = "scope.caller";

    /// <summary>A generated handler not written yet.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string NotImplemented = "not_implemented";

    /// <summary>
    /// An <see cref="IParentScopedPrincipal"/>'s work for a partition not under its parent as the unit of work opened, or
    /// where no parent holds it: nothing was read. Or a call counted by its parent's quota (<see cref="QuotaBy.Parent"/>)
    /// where it runs under none: nothing was counted, and its handler didn't run.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ParentElsewhere = "scope.parent";

    /// <summary>
    /// An <see cref="IMemberPrincipal"/>'s work for a partition it isn't a member of as the unit of work opened: nothing
    /// was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string NotAMember = "scope.member";

    /// <summary>
    /// An <see cref="IGuestPrincipal"/>'s work beyond its own partition and what's in no one's: nothing was read, whatever
    /// the access policy grants.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string GuestElsewhere = "scope.guest";

    /// <summary>
    /// A holder where none may be: a caller held to one (<see cref="IHeldPrincipal"/>) outside its own scope's key or reaching every
    /// holder (<see cref="Holders.Any"/>), an input naming one (<see cref="IHeldOperation"/>) sent by anyone but the platform, or
    /// named outside a partition; or a stream's caller now holding another. Nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string HolderElsewhere = "scope.holder";

    /// <summary>None of the member's roles grants the access (<c>LeveeOptions.Membership</c>): nothing was read.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string RoleRefused = "scope.role";

    /// <summary>
    /// It would leave no holder of the top role (the first <c>LeveeOptions.Membership</c> declares), in a partition or at a
    /// parent's level: a change that takes it from its last holder, revoking them included, or a lesser role granted where no
    /// one holds it yet. Nothing was written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string LastOwner = "scope.last_owner";

    /// <summary>
    /// A role a tenant defined (<c>TenantRole</c>) asked for where it isn't one: not homed at the partition or its parent, or at
    /// the parent's level not the parent's, or deleted; or an invitation accepted that names such a role, which stays pending.
    /// Nothing was written.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string RoleUnknown = "role.unknown";

    /// <summary>A role a tenant defines named as another role its home has already: nothing was written.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string RoleTaken = "role.taken";

    /// <summary>
    /// A role a tenant defined removed while a member it reaches holds it, or a pending invitation there names it: nothing was
    /// written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string RoleHeld = "role.held";

    /// <summary>
    /// A role defined from a partition's write where the partition is under a parent, whose roles are defined at its level: nothing
    /// was written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string RoleAtParent = "role.at_parent";

    /// <summary>
    /// A founding write (<c>Joins = Join.Found</c>) for a partition with a member or an audited write: nothing was read or
    /// written.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Taken = "scope.taken";

    /// <summary>
    /// A parent's ending (<c>IMemberships.EndParentAsync</c>) refused while something Levee can't end with it still holds it:
    /// a partition under it whose only holder of the top role is the parent's, or a credential receipt still open for a client
    /// at it. Nothing was changed.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ParentHeld = "scope.parent_held";

    /// <summary>
    /// A partition's ending (<c>IMemberships.EndAsync</c>) refused while something Levee can't end with it still holds it: the
    /// partition is under a parent, or a module keeping rows of it refuses (a credential receipt still open). Nothing was changed.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string PartitionHeld = "scope.partition_held";

    /// <summary>
    /// The partition was ended (<c>IMemberships.EndAsync</c>): nothing in it is read or written from then on, in any scope of it,
    /// by any caller; and the write that ended it grants, invites and issues nothing after. Its key never comes back. A job or a
    /// process of it ends with it, never attempted again.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string PartitionEnded = "scope.ended";

    /// <summary>
    /// An account's ending (<c>ICallerAccount.EndAsync</c>, or <c>JudgeAsync</c> before it) asked for by a caller that isn't a
    /// person ending their own, signed in with their own token and sending the write themselves: a third-party client acting for
    /// them, staff, a guest, a key or a server's client, a job or a process run for them, a write sent from inside another, an
    /// assistant's or an MCP call. Nothing was changed.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccountPersonOnly = "account.person_only";

    /// <summary>
    /// A membership asked for a subject whose account was ended (<c>ICallerAccount.EndAsync</c>): a grant, an acceptance, a
    /// founding or the Tool's, whichever waited on the ending. Nothing was changed; the subject never comes back.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string AccountEnded = "account.ended";

    /// <summary>
    /// An acceptance (<c>Joins = Join.Invited</c>) no pending invitation to the person's verified addresses matches (none,
    /// expired, revoked, declined, accepted): nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string Uninvited = "scope.uninvited";

    /// <summary>
    /// An acceptance that names its invitation (<see cref="IAcceptsInvitation"/>, the id its email linked to) found it pending
    /// to an address the person doesn't hold: they're signed in as another account. Its message names the invited address
    /// masked; nothing was read or joined.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string InvitationAnotherAddress = "invitation.another_address";

    /// <summary>
    /// The caller's credential (an API key, a registered client) lacks the operation's access word: nothing was read. Asked
    /// once the access policy grants the call, so it holds whatever the policy grants; a call the policy refuses is its refusal.
    /// A credential's call asking for what only a person's own session reaches (their consents, <c>IConsents</c>) is refused
    /// it too, its write rolled back.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccessNotGranted = "access.not_granted";

    /// <summary>
    /// A client staff connected asked for work that runs later (a job): nothing was queued. A staff connection is held to its
    /// consent and its grant as each call is made, and queued work would run where neither is read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string StaffConnectionQueued = "staff.connection_queued";

    /// <summary>A key would get an access word its issuer lacks (what a member's roles grant, a key's own access): nothing was issued.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccessBeyondIssuer = "access.beyond_issuer";

    /// <summary>A key would get an access word no operation declares, or none: nothing was issued.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string AccessUnknown = "access.unknown";

    /// <summary>
    /// A role a tenant defines would grant an access word the app doesn't let a tenant hand out (<c>Assignable</c>), or none:
    /// nothing was written.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string AccessUnassignable = "access.unassignable";

    /// <summary>
    /// A key or a client would get an access word of Levee's own operations' (under <c>levee.</c>), which no credential is issued,
    /// whoever asks: nothing was issued.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string AccessReserved = "access.reserved";

    /// <summary>
    /// No receipt here that the caller may redeem: unknown, another's, redeemed, cancelled, lapsed, or its delegate's consent
    /// withdrawn, alike. Nothing was made.
    /// </summary>
    [LeveeCode(ErrorKind.NotFound)]
    public const string ReceiptUnavailable = "credential.receipt_unavailable";

    /// <summary>A write in a read-only unit of work: the contract or the handler is wrong.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string UndeclaredWrite = "effects.undeclared";

    /// <summary>A write outside the unit of work's scope.</summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ScopeViolation = "scope.violation";

    /// <summary>A duplicate the store refused: what a repeated <see cref="Idempotency.Conflicts"/> write gets.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Conflict = "conflict";

    /// <summary>A check, foreign key or trigger refused the change: repeating it can't help.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ConstraintViolation = "store.constraint";

    /// <summary>Transactions collided (a serialization failure, a deadlock, a lock waited on past its bound): try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Contention = "store.contention";

    /// <summary>The store unreachable, or timed out: try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string StoreUnavailable = "store.unavailable";

    /// <summary>A stream's caller couldn't be rechecked (an identity lookup failed or timed out): open it again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string CallerUnconfirmed = "caller.unconfirmed";

    /// <summary>
    /// A resumable stream's caller now sees another view of it than it opened with (another role where it reads): open it
    /// again, which reads what is whole, the reader told to discard what it holds.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ViewChanged = "stream.view_changed";

    /// <summary>
    /// The access token a stream opened with expired, and nothing it was issued under ended: open it again with a fresh one,
    /// from the last position it handed where it resumes.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string CredentialExpired = "stream.credential_expired";

    /// <summary>
    /// An update or delete found no row: changed first (a concurrency token), or hidden from the scope by row-level
    /// security. Nothing was written; repeating it as is can't help.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string Stale = "store.stale";

    /// <summary>
    /// A value its column's type refuses (not of the type, as a scope key not the policy's uuid; out of range; too long).
    /// SQL's other data exceptions are the query's bug.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidValue = "store.invalid_value";

    /// <summary>A client couldn't reach the platform, or what answered wasn't it (a proxy's error page): try again.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string Unreachable = "platform.unreachable";

    /// <summary>
    /// A vendor unreachable, never had the request whole (408), failed (5xx) or too slow: try again, after <see
    /// cref="Error.RetryAfter"/> when it said. Every vendor action is safe to send again, by nature or by its key.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderUnavailable = "provider.unavailable";

    /// <summary>A vendor's rate limit (429): try again after <see cref="Error.RetryAfter"/>, when it said.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderRateLimited = "provider.rate_limited";

    /// <summary>
    /// A vendor answered outside its contract (a status its action doesn't read, a body not its record): repeating can't
    /// help.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ProviderUnexpectedResponse = "provider.unexpected_response";

    /// <summary>
    /// A vendor refused the call's credential (revoked, disabled, refused again once had afresh): nothing helps until the
    /// platform fixes the connection's credential.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderCredentialRefused = "provider.credential_refused";

    /// <summary>
    /// The sealed credential doesn't open under its own row (copied, altered, its key gone from the ring), or lacks or
    /// can't carry a member the send needs: nothing was sent; nothing helps until the tenant enters it again.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderCredentialUnreadable = "provider.credential_unreadable";

    /// <summary>
    /// The key ring's store (or its KMS) didn't answer for the sealed credential's key: nothing was sent; try again once it
    /// answers.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string ProviderCredentialUnavailable = "provider.credential_unavailable";

    /// <summary>
    /// The connection's OAuth grant can't be sent with: never consented to, disconnected, or spent (the vendor refused its
    /// refresh token, or a refresh may have reached it with no answer that could be kept). Nothing was sent, and nothing helps
    /// until the user consents again.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderConsentRequired = "provider.consent_required";

    /// <summary>
    /// A consent overtaken: its code delivered before (a callback twice), or the connection's consent changed while it, or a
    /// send under the one before, was under way. Nothing was exchanged or sent under the other; what stands is the other's.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ProviderConsentSuperseded = "provider.consent_superseded";

    /// <summary>
    /// A pending consent confirmed as continuing a consent (<c>ConfirmContinuingAsync</c>) that isn't the one standing: the
    /// connection disconnected or its grant retired, never consented to, or another consent standing. Nothing was confirmed, and
    /// the pending consent still waits: confirm it without the continuation, its poll cursors starting afresh, or reject it.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string ProviderConsentDiscontinued = "provider.consent_discontinued";

    /// <summary>
    /// No attempt of the caller's, begun in this scope for this provider, waits for that consent's callback: never begun, finished
    /// already, ended, begun again since, disconnected, or another's. Nothing was spent; the user begins again.
    /// </summary>
    [LeveeCode(ErrorKind.NotFound)]
    public const string ProviderConsentUnknown = "provider.consent_unknown";

    /// <summary>
    /// A tenant's endpoint URL (<c>TenantEndpoint.Of(url)</c>) the platform won't send to (not https, user info or a
    /// fragment, an IP literal a tenant may not reach): the tenant gives another.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string ProviderEndpointRefused = "provider.endpoint_refused";

    /// <summary>
    /// A tenant's endpoint resolved, as the send connected, to an address a tenant may not reach (loopback, private,
    /// link-local, cloud metadata): nothing was sent; nothing helps until it points elsewhere.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ProviderDestinationRefused = "provider.destination_refused";

    /// <summary>
    /// A document's body (<c>ProviderContent</c>) larger than its provider holds for a call (<c>ProviderOptions.MaxRequestBytes</c>):
    /// nothing was recorded or sent, and repeating it can't help.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string ProviderRequestTooLarge = "provider.request_too_large";

    /// <summary>
    /// An endpoint subscribed to an event name the catalog doesn't publish to a tenant: no write operation's event, nor an
    /// event the app declares (<c>[ProductEvent]</c>). Nothing was subscribed.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string WebhookEventUnknown = "webhooks.event_unknown";

    /// <summary>
    /// The job's <c>JobOptions.Deadline</c> passed: not run, and none of it that changes a vendor sent. Repeating it can't
    /// help.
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
    /// A delivery found what decides its next step undecided (no project takes the conversation): tried later, nothing
    /// recorded.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string InboundUndecided = "inbound.undecided";

    /// <summary>A delivery whose payload isn't its source's record, or names no event: kept, not processed.</summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InboundUnreadable = "inbound.unreadable";

    /// <summary>
    /// A delivery whose connection is gone or rebound since it was accepted (reassigned, moved scope): never processed as
    /// its holder now.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string InboundBindingChanged = "inbound.binding_changed";

    /// <summary>
    /// A platform-bound delivery handed to a partition after writing at the platform's level, or to another than an earlier
    /// attempt: it goes to one partition, once, so it ends refused.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string InboundHandedElsewhere = "inbound.handed_elsewhere";

    /// <summary>
    /// A read a source's filter sent past the lookups its source's filters may have running at once: the delivery is kept
    /// without the filter's decision.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string InboundFilterBusy = "inbound.filter_busy";

    /// <summary>A vendor's delivery whose attempts were spent on failures that may pass: kept, and replayable.</summary>
    [LeveeCode(ErrorKind.Unavailable)]
    public const string InboundAttemptsSpent = "inbound.attempts_spent";

    /// <summary>
    /// A key that isn't one (empty, over 255 characters, a control character), or any from an anonymous caller: a key is a
    /// signed-in caller's.
    /// </summary>
    [LeveeCode(ErrorKind.Validation)]
    public const string InvalidIdempotencyKey = "idempotency.invalid_key";

    /// <summary>The key was sent before with other input: a key names one request.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string IdempotencyMismatch = "idempotency.mismatch";

    /// <summary>The key's request was done already, its result not kept: it carries a secret, shown once.</summary>
    [LeveeCode(ErrorKind.Conflict)]
    public const string IdempotencyReplayed = "idempotency.replayed";

    /// <summary>
    /// A request other than a GET without its page's antiforgery token, or with a stale one (a sign-in since): reload the
    /// page.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string AntiforgeryInvalid = "antiforgery.invalid";

    /// <summary>
    /// A live page's stream ended: the browser's caller changed (signed out, or in as another). The page loads again as
    /// whoever is signed in.
    /// </summary>
    [LeveeCode(ErrorKind.Unauthenticated, Web = true)]
    public const string CallerChanged = "live.caller_changed";

    /// <summary>
    /// The visitor's address started its hour's guests already (the provider's <c>GuestsPerAddressPerHour</c>): try again
    /// after <see cref="Error.RetryAfter"/>. 429 over HTTP: the visitor's own rate, not the provider down.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Web = true, Status = 429)]
    public const string GuestsTooMany = "guest.too_many";

    /// <summary>The provider refused the visitor a guest: the app's sign-in decision, or its attestation, said no.</summary>
    [LeveeCode(ErrorKind.Forbidden, Web = true)]
    public const string GuestRefused = "guest.refused";

    /// <summary>
    /// The provider couldn't make the visitor a guest just now (out of reach, failing, or its decision unanswered), or the guest an
    /// earlier try made is back in the browser with its token's refresh unanswered: try again. A start that just reserved its
    /// guest's credential and may be sent again (never a try sent again already, nor one sent before a sign-out), answered by
    /// <c>LeveeResults.Failure</c>, is a 307 instead, sending the form again once with its query marked <c>levee_reserved</c>.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Web = true)]
    public const string GuestUnavailable = "guest.unavailable";

    /// <summary>
    /// The request that would start a guest carries no key of its form's (<c>&lt;GuestKey /&gt;</c>, or an <c>HxForm</c>'s), or no
    /// antiforgery cookie to tie it to its browser: nothing was made, since a resubmission couldn't be told from a second visitor.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string GuestKeyMissing = "guest.key_missing";

    /// <summary>
    /// The address a first-party sign-in is asked to send a code to is neither an email nor a phone number (<c>+</c> and 8 to 15
    /// digits), or its kind of code isn't one the provider sends: nothing was sent.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string SignInAddressInvalid = "sign_in.address_invalid";

    /// <summary>
    /// The address signs in at the provider (routed to an external login): send the browser to the web's sign-in, which goes
    /// there. Nothing was sent or spent.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden, Web = true)]
    public const string SignInElsewhere = "sign_in.elsewhere";

    /// <summary>
    /// Sign-in is invite-only (<c>o.SignIn.InviteOnly()</c>) and the address just proved has no account, and no pending
    /// invitation names it: no account was made. Sign in with the address the invitation was sent to.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden, Web = true)]
    public const string SignInUninvited = "sign_in.uninvited";

    /// <summary>
    /// The code isn't the one live for this browser's challenge (mistyped, or a newer send replaced it): try it again (a few tries a
    /// challenge), or send a new one.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string SignInCodeWrong = "sign_in.code_wrong";

    /// <summary>
    /// No code is live for this browser's challenge: it expired, was used, its tries are spent, or none was asked for in this
    /// browser. Fix: send a new code (<c>SendSignInCodeAsync</c>); no wait makes this one work again.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string SignInCodeExpired = "sign_in.code_expired";

    /// <summary>
    /// The visitor's address asked for its hour's challenges: try again after <see cref="Error.RetryAfter"/>. 429 over HTTP: the
    /// visitor's own rate. (A code whose tries are spent is <see cref="SignInCodeExpired"/>: a new code, not a wait.)
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Web = true, Status = 429)]
    public const string SignInTooMany = "sign_in.too_many";

    /// <summary>
    /// The verification is spent, expired, another browser's or another client's: verify the address again. Nothing was signed in.
    /// </summary>
    [LeveeCode(ErrorKind.Validation, Web = true)]
    public const string SignInVerificationInvalid = "sign_in.verification_invalid";

    /// <summary>
    /// The provider refused the sign-in: the app's sign-in decision said no, the account can't sign in (locked out, or the
    /// address isn't one it signs in by), or the web isn't a first-party client. No one was signed in; a guest the browser held by
    /// its claim alone, given back as the code was asked for, is the browser's again, its cookie and the page's token with it.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden, Web = true)]
    public const string SignInRefused = "sign_in.refused";

    /// <summary>Someone is signed in on this browser already: sign them out first. Nothing was redeemed.</summary>
    [LeveeCode(ErrorKind.Conflict, Web = true)]
    public const string SignInSignedIn = "sign_in.signed_in";

    /// <summary>
    /// The browser's session changed since its code was sent (signed out, or another guest or person since): no one was signed in
    /// here. Send a new code from where the browser is now: a change seen only as the session was written finds the verification
    /// spent already, the tokens it issued asked to be revoked.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict, Web = true)]
    public const string SignInSessionChanged = "sign_in.session_changed";

    /// <summary>
    /// The browser's guest went to the person an earlier sign-in on this browser proved: sign in as them, or sign out. No one
    /// was signed in over it.
    /// </summary>
    [LeveeCode(ErrorKind.Conflict, Web = true)]
    public const string SignInGuestMoved = "sign_in.guest_moved";

    /// <summary>The app's <c>Guests(...)</c> operation refused to move the guest's work to the person: no one was signed in, and the guest is kept.</summary>
    [LeveeCode(ErrorKind.Forbidden, Web = true)]
    public const string SignInGuestRefused = "sign_in.guest_refused";

    /// <summary>The provider couldn't be asked, or couldn't answer just now (its decision unanswered, a guest's move unsettled): try again.</summary>
    [LeveeCode(ErrorKind.Unavailable, Web = true)]
    public const string SignInUnavailable = "sign_in.unavailable";

    /// <summary>
    /// The session's token expired and the provider couldn't refresh it just now (out of reach, failing, or a guest's merge
    /// undecided): the session is kept until its own end, and the next request asks again.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Web = true)]
    public const string SessionUnavailable = "session.unavailable";

    /// <summary>The person denied the device's sign-in: it isn't signed in.</summary>
    [LeveeCode(ErrorKind.Forbidden, Client = true)]
    public const string DeviceDenied = "device.denied";

    /// <summary>The sign-in code expired unanswered: start the sign-in again.</summary>
    [LeveeCode(ErrorKind.Unauthenticated, Client = true)]
    public const string DeviceExpired = "device.expired";

    /// <summary>
    /// The operation's <see cref="QuotaAttribute"/> is spent this window: try again after <see cref="Error.RetryAfter"/>.
    /// 429 over HTTP: the caller's own rate, not the platform down.
    /// </summary>
    [LeveeCode(ErrorKind.Unavailable, Status = 429)]
    public const string QuotaExceeded = "quota.exceeded";

    /// <summary>
    /// The operation is behind a flag (<see cref="GatedAttribute"/>) that's off for the partition it runs in: its plan doesn't
    /// turn it on, or the platform turned it off there.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string FlagOff = "flag.off";

    /// <summary>
    /// A module of Levee's own declares the operation the platform's staff's alone, and the caller isn't staff, nor did the
    /// app open the operation to it (<c>o.BeyondStaff&lt;TOperation&gt;()</c>): nothing was read.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string StaffOnly = "access.staff_only";

    /// <summary>
    /// The operation is destructive, and no person approved this very call (its operation, its whole input, its caller): nothing
    /// was done. The message carries the receipt a person approves it by, where the app composes an approval.
    /// </summary>
    [LeveeCode(ErrorKind.Forbidden)]
    public const string ApprovalRequired = "approval.required";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Internal, Unauthenticated, UnknownOperation, InvalidInput, Streams, AnswersOnce, ScopeMissing, ScopeUndeclared, CallerUnscoped, ParentElsewhere, NotAMember, GuestElsewhere, HolderElsewhere, RoleRefused, LastOwner, Taken, ParentHeld, PartitionHeld, PartitionEnded, AccountPersonOnly, AccountEnded, Uninvited, InvitationAnotherAddress, AccessNotGranted, AccessBeyondIssuer, AccessUnknown, AccessReserved, ReceiptUnavailable, StaffConnectionQueued, Cancelled, NotImplemented,
        UndeclaredWrite, ScopeViolation, Conflict, ConstraintViolation, Contention, StoreUnavailable, Stale, InvalidValue, CallerUnconfirmed, ViewChanged, CredentialExpired,
        InvalidIdempotencyKey, IdempotencyMismatch, IdempotencyReplayed, Unreachable, ProviderUnavailable, ProviderRateLimited, ProviderUnexpectedResponse,
        ProviderCredentialRefused, ProviderCredentialUnreadable, ProviderCredentialUnavailable, ProviderConsentRequired, ProviderConsentSuperseded, ProviderConsentDiscontinued, ProviderConsentUnknown, ProviderEndpointRefused, ProviderDestinationRefused, ProviderRequestTooLarge, WebhookEventUnknown, JobDeadlinePassed, EffectInFlight, EffectMayHaveActed, InboundUndecided, InboundUnreadable, InboundBindingChanged, InboundHandedElsewhere, InboundFilterBusy, InboundAttemptsSpent,
        QuotaExceeded, FlagOff, StaffOnly, ApprovalRequired, RoleUnknown, RoleTaken, RoleHeld, RoleAtParent, AccessUnassignable,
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
