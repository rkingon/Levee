using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// One send of an action, through every attempt the pipeline makes of it: what the retries, the handler at the wire and the
/// typed client share, carried on each attempt's message. It tells each attempt as an event of the call's span and a log,
/// both under the call's id and the operation it's made in, and maps how the call ended onto Levee's failures. What it tells
/// is the exchange's shape (statuses, lengths, codes), never a body: a log has no way to hide what a body holds that its
/// record's marks don't model, so it holds none of it.
/// </summary>
internal sealed partial class ProviderCall
{
    public static readonly HttpRequestOptionsKey<ProviderCall> Key = new("Levee.Http.ProviderCall");

    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private int _attempts;
    private int _entered;
    private volatile bool _ended;
    private int _everReached;
    private ProviderAttempt? _attempt;
    private readonly long _started;

    /// <param name="id">The call's id, as it's logged and traced: a billed send's own id, so its record, its logs and the
    /// vendor's are matched; otherwise its span's.</param>
    /// <param name="started">When it began, if before now (<see cref="ProviderRequest.Started"/>).</param>
    public ProviderCall(ProviderRegistration provider, ProviderAction action, ProviderSnapshot request, string? operation, Activity? activity, ILogger log,
        TimeProvider time, string? id = null, long? started = null)
    {
        Provider = provider;
        Action = action;
        Request = request;
        Operation = operation ?? "(none)";
        Activity = activity;
        _log = log;
        _time = time;
        _started = started ?? time.GetTimestamp();
        Id = id ?? activity?.SpanId.ToHexString() ?? ActivitySpanId.CreateRandom().ToHexString();
        activity?.SetTag("levee.provider", provider.Name);
        activity?.SetTag("levee.provider.action", action.Name);
        activity?.SetTag("levee.provider.call", Id);
        activity?.SetTag("levee.provider.connection", request.Connection);
        if (request.Endpoint is { } endpoint)
        {
            activity?.SetTag("levee.provider.origin", endpoint.Origin);
        }
        if (operation is not null)
        {
            activity?.SetTag(Telemetry.Tag.Operation, operation);
        }
    }

    public ProviderRegistration Provider { get; }
    public ProviderAction Action { get; }
    public ProviderSnapshot Request { get; }
    public string Operation { get; }
    public string Id { get; }
    public Activity? Activity { get; }
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>How its answer is held, and so where each attempt ends: read whole within it, or streamed.</summary>
    public required AnswerRead Answer { get; init; }

    /// <summary>Its caller's cancellation, which a streamed answer is read under too, past the send that returned it.</summary>
    public CancellationToken Sending { get; init; }

    /// <summary>The latest time an attempt of it is handed to the transport: its job's deadline, for an action that changes the vendor.</summary>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>Where each attempt is published as a product event, when the app drains them; null costs nothing.</summary>
    public ObservedEvents? Events { get; init; }

    /// <summary>The call whose handler sends it, as the dispatcher observed it; null outside any handler.</summary>
    public ProviderCaller? Caller { get; init; }

    /// <summary>The status of the answer its action's read was handed, whatever a handler of the app's made of the wire's.</summary>
    public int? ReadStatus { get; set; }

    /// <summary>The SDK call whose request it sends, whose end it leaves within too; null for a request of Levee's own making.</summary>
    public SdkCall? Scope { get; init; }

    /// <summary>The send it's a call of: its own, or, where it's sent again after its credential was refused, the first call's.</summary>
    public ProviderSend Send { get; init; } = new();

    /// <summary>The call of an <see cref="Acts.Once"/> action it's a send of, whose claim is held as each attempt is handed over.</summary>
    public OnceRun? Once { get; init; }

    /// <summary>The store asked, as each attempt is handed over, whether the consent its credential is under still stands; null for any other credential.</summary>
    public Func<CancellationToken, Task<OAuthHanded>>? Held { get; init; }

    /// <summary>The job's mark that its run handed this send over, committed at the edge before each attempt leaves; null where none is kept.</summary>
    public Func<CancellationToken, Task>? Reach { get; init; }

    /// <summary>
    /// How Development answered it (<see cref="ProviderDev"/>): captured (a stand-in's, a delivery's, a drop's or a recording's
    /// answer, the last <see cref="DevReplayed"/>), passed through (sent on to the vendor, its answer recorded), refused (off,
    /// or no answer to give); null where nothing of Development's met it, which is the vendor's own path.
    /// </summary>
    public DevDisposition? DevDisposition { get; set; }

    /// <summary>
    /// The current attempt answered from what a recorded provider kept, which its trace says apart from a capture: the
    /// attempt's own, so a retry answered otherwise (a handler of the app's, before the wire) never inherits it.
    /// </summary>
    public bool DevReplayed => Current?.DevReplayed == true;

    /// <summary>Development answered the current attempt from what a recorded provider kept.</summary>
    public void Replayed()
    {
        if (Current is { } attempt)
        {
            attempt.DevReplayed = true;
        }
    }

    /// <summary>
    /// Levee answered the current attempt in the vendor's place with <paramref name="answer"/> (null where it never answers, a
    /// stand-in's timeout), as <paramref name="by"/> names it in the attempt's line.
    /// </summary>
    public HttpResponseMessage StoodIn(string by, HttpResponseMessage? answer)
    {
        if (Current is { } attempt)
        {
            attempt.StoodIn = (by, answer);
        }
        return answer!;
    }

    /// <summary>
    /// The answer Development made in place of sending it (<see cref="DevUses.Drop"/>): where that answer is the one read, a
    /// <c>Unit</c> action succeeds whatever status its read takes.
    /// </summary>
    public HttpResponseMessage? Dropped { get; set; }

    /// <summary>The record its 2xx is read as, where the action reads it by Levee's read (<c>SendAsync&lt;T&gt;(request, ct)</c>); null for its own read.</summary>
    public Type? Reads { get; init; }

    /// <summary>Whether any attempt of it was handed to the wire, but one whose connection was never made.</summary>
    public bool EverReached => Volatile.Read(ref _everReached) > 0;

    /// <summary>Whether its deadline has passed: the attempt goes no further than the transport's edge.</summary>
    public bool PastDeadline() => Deadline is { } due && _time.GetUtcNow() > due;

    /// <summary>A send its job's deadline stopped before the transport: nothing of it reached the vendor, and another try can't either.</summary>
    public static Error DeadlinePassed(string provider, string action) =>
        Error.Conflict(LeveeErrors.JobDeadlinePassed, $"{provider} {action} wasn't sent: its job's deadline passed.");

    /// <summary>The call a message of the provider's carries: only a typed client sends through the provider's client.</summary>
    public static ProviderCall Of(HttpRequestMessage request) =>
        request.Options.TryGetValue(Key, out var call)
            ? call
            : throw new InvalidOperationException("A provider's HttpClient sends only through its typed client's ProviderClient<T>: take the typed client instead.");

    /// <summary>
    /// The call handed to Levee's retries, once: a handler outside them that hands it over again would have a new run of
    /// attempts made of one send, under one record.
    /// </summary>
    public void Enter()
    {
        if (_ended)
        {
            throw new InvalidOperationException(ProviderChecks.SentOutsideItsAttempt.Format(Provider.Name, Action.Name));
        }
        if (Interlocked.Exchange(ref _entered, 1) == 1)
        {
            throw new InvalidOperationException(ProviderChecks.CallEnteredTwice.Format(Provider.Name, Action.Name));
        }
    }

    /// <summary>An attempt starting through the provider's handlers, under its own <paramref name="token"/> (its timeout, the call's and its caller's).</summary>
    public ProviderAttempt Begin(CancellationToken token)
    {
        var attempt = new ProviderAttempt(Interlocked.Increment(ref _attempts), _time.GetTimestamp(), Send.Gate, token);
        Volatile.Write(ref _attempt, attempt);
        return attempt;
    }

    private ProviderAttempt? Current => Volatile.Read(ref _attempt);

    /// <summary>Its send through the provider's client returned, however: nothing of it leaves after, whoever still holds a message of it.</summary>
    public void End()
    {
        lock (Send.Gate)
        {
            _ended = true;
        }
    }

    /// <summary>The status the current attempt was answered with, or null when it wasn't.</summary>
    public int? Status => Current?.Status;

    /// <summary>
    /// Whether the current attempt was handed to the wire. Once it was, no failure proves it never reached the vendor: .NET's
    /// own handler resends on a new connection after a pooled one closed under it, so a connection's failure may follow a
    /// send the vendor received.
    /// </summary>
    public bool MayHaveReached => Current?.Reached == true;

    /// <summary>
    /// Whether the current attempt may be sent again within the call: never once its send's streamed answer opened
    /// (<see cref="ProviderSend.Opened"/>); otherwise always, unless its action may not be repeated
    /// (<see cref="Resend.BeforeTheWire"/>) and it may have reached the vendor. Its caller's retry (a job's) is the one that
    /// sends such a call again, as a run of its own.
    /// </summary>
    public bool MaySendAgain => !Send.Opened && (Action.Resend == Resend.Freely || !MayHaveReached);

    /// <summary>What's left of <paramref name="total"/>, the call's one deadline, measured from when it began; never none, so a call begun past it is timed out at once.</summary>
    public TimeSpan Left(TimeSpan total) => total - _time.GetElapsedTime(_started) is var left && left > TimeSpan.Zero ? left : TimeSpan.FromTicks(1);

    /// <summary>The answer held as the call reads it (<see cref="AnswerRead"/>), a streamed answer's opening kept for every attempt after it.</summary>
    public async Task HoldAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (await Answer.HoldAsync(response, Send.Open, ct))
        {
            Send.Open();
        }
    }

    /// <summary>
    /// At the transport's edge, as the wire answers: a streamed 2xx's first bytes read there, so the send is opened beneath
    /// every handler, and none of them can hand it over again once the vendor began answering.
    /// </summary>
    public Task OpenAsync(HttpResponseMessage response, CancellationToken ct) =>
        Answer.Streamed && response.IsSuccessStatusCode ? HoldAsync(response, ct) : Task.CompletedTask;

    /// <summary>
    /// <paramref name="attempt"/>'s connection was never made (its name unresolved, refused, its TLS handshake failed), by a
    /// transport that reuses no connection, so nothing of it was written: it reached no one, and may be sent again.
    /// </summary>
    public void NeverConnected(ProviderAttempt attempt)
    {
        attempt.NeverConnected();
        Interlocked.Decrement(ref _everReached);
    }

    /// <summary>
    /// The status the vendor itself answered the current attempt with, as its headers arrived at the last handler before the
    /// wire: apart from what a handler of the app's answers the caller (a cache's fallback, a status rewritten), which is
    /// never the vendor's. Null when nothing came back from the wire.
    /// </summary>
    public int? WireStatus => Current?.WireStatus;

    /// <summary>Whether a refusal at the wire is of the only request the current attempt sent (<see cref="ProviderAttempt.Refusable"/>).</summary>
    public bool Refusable => Current?.Refusable == true;

    /// <summary>Levee's code for how the current attempt's exchange failed at the wire, or null.</summary>
    public string? WireFailure => Current?.WireFailure;

    public void WireFailed(ProviderAttempt attempt, Exception failure) => attempt.WireFailed(Failure(failure)?.Code ?? LeveeErrors.Internal);

    /// <summary>
    /// Whether <paramref name="attempt"/> may be handed to the transport now, the one check every hand-off passes at the
    /// transport's edge, whatever handler hands it there and with whatever token: refused if it isn't the call's open
    /// attempt (a handler sending it after the attempt ended), if the token it was handed, the attempt's or the caller's is
    /// cancelled, if its job's deadline, the call's total timeout or the attempt's own has passed on the call's clock (a
    /// timer that hasn't fired yet is no leave to send), or once the send's streamed answer opened. Counted as a hand-off
    /// of the attempt, refused the second time where its action may not be sent again once it may have reached the vendor.
    /// The admission it answers is checked once more as the attempt leaves, after what Levee awaits before it.
    /// </summary>
    public Admission Admit(ProviderAttempt attempt, CancellationToken handed)
    {
        Hold(attempt, handed);
        if (attempt.HandOff() > 1 && Action.Resend == Resend.BeforeTheWire)
        {
            throw new InvalidOperationException(Action.Billed ? ProviderChecks.BilledHandedTwice.Format(Provider.Name, Action.Name)
                : Action.Acts == Acts.Once ? ProviderChecks.OnceHandedTwice.Format(Provider.Name, Action.Name)
                : ProviderChecks.HandedTwice.Format(Provider.Name, Action.Name));
        }
        // An SDK call's end cancels it too, past whatever its transport's own link to the SDK was let go when a handler answered early.
        return new Admission(this, attempt, CancellationTokenSource.CreateLinkedTokenSource([handed, attempt.Token, Sending, Scope?.Lifetime ?? default]));
    }

    private void Hold(ProviderAttempt attempt, CancellationToken handed)
    {
        if (_ended || !ReferenceEquals(attempt, Current) || attempt.Closed)
        {
            throw new InvalidOperationException(ProviderChecks.SentOutsideItsAttempt.Format(Provider.Name, Action.Name));
        }
        if (Scope is { Closed: true })
        {
            throw new InvalidOperationException(SdkChecks.Undeclared.Format(Provider.Name, Request.Method));
        }
        handed.ThrowIfCancellationRequested();
        attempt.Token.ThrowIfCancellationRequested();
        Sending.ThrowIfCancellationRequested();
        if (PastDeadline())
        {
            throw new DeadlinePassedException();
        }
        if (_time.GetElapsedTime(_started) >= Provider.Options.TotalTimeout)
        {
            throw new CallDueException();
        }
        if (_time.GetElapsedTime(attempt.Started) >= Provider.Options.AttemptTimeout)
        {
            throw new TimeoutRejectedException();
        }
        if (Send.Opened)
        {
            throw new InvalidOperationException(ProviderChecks.StreamSentAgain.Format(Provider.Name, Action.Name));
        }
    }

    /// <summary>
    /// The attempt leaving now: held again as at its admission, and the transport's send started, under the send's gate,
    /// which its attempts' ends, its call's end and its stream's opening take too, and its SDK call's, which that call's end
    /// takes, so a hand-off is started within its attempt, its call, its SDK call and before the vendor began answering, or
    /// never. Its task is awaited outside the gates.
    /// </summary>
    private Task<HttpResponseMessage> Leave(ProviderAttempt attempt, Func<CancellationToken, Task<HttpResponseMessage>> send, Action? place, CancellationToken token)
    {
        lock (Send.Gate)
        {
            if (Scope is not { } scope)
            {
                return Leaving(attempt, send, place, token);
            }
            lock (scope.Gate)
            {
                return Leaving(attempt, send, place, token);
            }
        }
    }

    /// <param name="place">What goes on only as the attempt leaves (the provider's key), after its last hold and before it's told it may have reached the vendor.</param>
    private Task<HttpResponseMessage> Leaving(ProviderAttempt attempt, Func<CancellationToken, Task<HttpResponseMessage>> send, Action? place, CancellationToken token)
    {
        Hold(attempt, token);
        place?.Invoke();
        attempt.Leaving();
        Interlocked.Increment(ref _everReached);
        return send(token);
    }

    /// <summary>One hand-off of an attempt, admitted at the transport's edge: sent under its token, which every token it answers to cancels.</summary>
    public sealed class Admission(ProviderCall call, ProviderAttempt attempt, CancellationTokenSource linked) : IDisposable
    {
        private readonly CancellationToken _token = linked.Token;

        public CancellationToken Token => _token;

        /// <summary>Whether it was handed to the transport: a failure after is the wire's.</summary>
        public bool Left { get; private set; }

        public Task<HttpResponseMessage> LeaveAsync(Func<CancellationToken, Task<HttpResponseMessage>> send, Action? place = null) => call.Leave(attempt, t =>
        {
            Left = true;
            return send(t);
        }, place, _token);

        public void Dispose() => linked.Dispose();
    }

    public long Timestamp() => _time.GetTimestamp();

    /// <summary>The call's clock, which a streamed answer's idle timeout runs on.</summary>
    public TimeProvider Clock => _time;

    /// <summary>Now, on the call's clock: what a signed attempt's timestamp is.</summary>
    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>
    /// The answer is read here, inside what's told, never before it, so a measure that throws never changes the answer the
    /// retries decide on. Its length is measured apart: one that can't be read is unknown, and the attempt is told by its
    /// status all the same.
    /// </summary>
    public void Answered(ProviderAttempt current, HttpResponseMessage response, long since)
    {
        current.Answered(response.StatusCode);
        var attempt = current.Number;
        Tell(() =>
        {
            var status = response.StatusCode;
            var length = Length(response);
            var elapsed = (long)_time.GetElapsedTime(since).TotalMilliseconds;
            Activity?.AddEvent(new ActivityEvent("levee.provider.attempt", tags: new ActivityTagsCollection
            {
                ["levee.provider.attempt"] = attempt,
                ["http.response.status_code"] = (int)status,
                ["http.response.body.size"] = length,
                ["levee.provider.elapsed_ms"] = elapsed,
            }));
            // Only the answer Levee made: a handler of the app's may have answered in its place.
            if (current.StoodIn is ({ } by, { } answer) && ReferenceEquals(answer, response))
            {
                LogStoodIn(_log, Provider.Name, Action.Name, attempt, (int)status, length, by, elapsed, Id, Operation);
            }
            else
            {
                LogAnswered(_log, Provider.Name, Action.Name, attempt, (int)status, length, elapsed, Id, Operation);
            }
            Meter(attempt, $"{(int)status / 100}xx", (int)status, null, elapsed);
        });
    }

    private static long? Length(HttpResponseMessage response)
    {
        try
        {
            return response.Content.Headers.ContentLength;
        }
        catch (Exception)
        {
            // A handler of the app's wrote the content: whatever reading its length throws, the size is unknown.
            return null;
        }
    }

    public void Failed(ProviderAttempt current, Exception failure, long since) => Tell(() =>
    {
        var attempt = current.Number;
        var elapsed = (long)_time.GetElapsedTime(since).TotalMilliseconds;
        // An attempt's own timeout and its caller both cancel it, which it can't tell apart.
        var kind = failure switch
        {
            OperationCanceledException => "cancelled",
            HttpRequestException { HttpRequestError: var error } => error.ToString(),
            _ => failure.GetType().Name,
        };
        Activity?.AddEvent(new ActivityEvent("levee.provider.attempt", tags: new ActivityTagsCollection
        {
            ["levee.provider.attempt"] = attempt,
            ["error.type"] = kind,
            ["levee.provider.elapsed_ms"] = elapsed,
        }));
        // Only where Levee never answered (a stand-in's timeout): a failure after its answer is another's.
        if (current.StoodIn is ({ } by, null))
        {
            LogStoodInFailed(_log, Provider.Name, Action.Name, attempt, kind, elapsed, by, Id, Operation);
        }
        else
        {
            LogFailed(_log, Provider.Name, Action.Name, attempt, kind, elapsed, Id, Operation);
        }
        var failed = Failure(failure) ?? Error.Internal(Id);
        Meter(attempt, failed.Code, null, failed, elapsed);
    });

    /// <summary>
    /// An attempt as a product event, under its caller: the shape of the exchange, its endpoint's origin and never its path,
    /// held in the process like every observed event. Nothing is built where nothing drains them.
    /// </summary>
    private void Meter(int attempt, string outcome, int? status, Error? error, long elapsed)
    {
        if (Events is not { } events)
        {
            return;
        }
        events.Publish(ObservedFacts.Provider(Caller, new ProductEventProvider(Provider.Name, Action.Name, outcome)
        {
            Call = Id,
            Attempt = attempt,
            Status = status,
            Connection = Request.Connection,
            Origin = Request.Endpoint?.Origin,
        }, _time.GetUtcNow().AddMilliseconds(-elapsed), status, error, elapsed, (Activity ?? Activity.Current)?.TraceId.ToHexString(),
            events.AppVersion));
    }

    /// <summary>The statuses Levee answers itself, from the status and headers alone: the action never reads their bodies.</summary>
    public static bool AnswersItself(HttpStatusCode status) => (int)status is 429 or 408 or >= 500;

    /// <summary>
    /// What Levee answers itself, before the action reads anything: a rate limit (429), a request the server never had whole
    /// (408), and anything of the server's (5xx). Each is transient, with the wait the vendor names: every action is safe to
    /// send again, by nature or by its key, so trying again is what can help.
    /// </summary>
    public Error? Refused(HttpResponseMessage response) => Refused((int)response.StatusCode, RetryAfter(response.Headers.RetryAfter));

    /// <summary>As <see cref="Refused(HttpResponseMessage)"/>, of a status said in the answer: a subscription's last event names one past its 200.</summary>
    public Error? Refused(int status, TimeSpan? wait) => status switch
    {
        429 => Unavailable(LeveeErrors.ProviderRateLimited, $"{Named} was refused by {Provider.Name}'s rate limit.", wait),
        408 => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} wasn't received whole by {Provider.Name} (408).", wait),
        >= 500 => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} failed at {Provider.Name} ({status}).", wait),
        _ => null,
    };

    /// <summary>
    /// A send that ended in an exception of the exchange's (out of time, the transport's, an answer broken off): transient,
    /// since sending it again is safe. Anything else (a handler's own failure that isn't the transport's) is a bug, thrown.
    /// </summary>
    public Error? Failure(Exception exception) => exception switch
    {
        DeadlinePassedException => DeadlinePassed(Provider.Name, Action.Name),
        CallDueException => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} didn't answer in time.", null),
        OnceClaimLostException => OnceAnswers.InFlight(Named),
        ConsentUnheldException e => e.Answer(Named),
        ReachUnmarkedException => Unavailable(LeveeErrors.StoreUnavailable, $"{Named} wasn't sent: its job's mark that it may reach {Provider.Name} couldn't be kept.", null),
        AnswerTooLargeException e => TooLarge(e.Max, e.Streamed),
        StreamRefusedException e => e.Error,
        _ when DestinationRefusedException.In(exception) is { } refused => Error.Forbidden(LeveeErrors.ProviderDestinationRefused,
            $"{Named} wasn't sent: the tenant's endpoint, {Request.Endpoint?.Origin}, resolved to an address that's {refused.Why}, which the platform doesn't send to."),
        TimeoutRejectedException or OperationCanceledException => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} didn't answer in time.", null),
        HttpRequestException e => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named}'s exchange with {Provider.Name} failed: {e.HttpRequestError}.", null),
        IOException => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named}'s exchange with {Provider.Name} broke off.", null),
        _ => null,
    };

    /// <summary>An answer whose body runs past what its provider reads: never read whole, and repeating it can't help.</summary>
    public Error TooLarge(long max, bool streamed = false)
    {
        var (setting, most) = streamed ? (nameof(ProviderOptions.MaxStreamBytes), "1 GiB") : (nameof(ProviderOptions.MaxAnswerBytes), "256 MiB");
        return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{Named}'s answer is over {max} bytes, more than {Provider.Name}'s answers are read to "
            + $"(ProviderOptions.{setting}), which isn't its contract. Fix: where {Provider.Name}'s contract answers this much, raise {setting} where its "
            + $"ProviderOptions are set (to at most {most}); past that, ask {Provider.Name} for less at a time (a page, a range).");
    }

    /// <summary>A streamed answer's event its read refused, past its 2xx.</summary>
    public Error UnexpectedEvent(string why) =>
        Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{Named}'s stream sent {why}, which isn't its contract.");

    /// <summary>A streamed answer the vendor broke off, saying so in an event: transient, as a connection that broke off is.</summary>
    public Error BrokeOff(string? why) =>
        Unavailable(LeveeErrors.ProviderUnavailable, $"{Named}'s stream was broken off by {Provider.Name}{(why is null ? "" : $": {why}")}.", null);

    /// <summary>A streamed answer that ended before the event its vendor always ends one with: cut off, as one that broke off is.</summary>
    public Error CutOff() =>
        Unavailable(LeveeErrors.ProviderUnavailable, $"{Named}'s stream ended before its last event.", null);

    /// <summary>A streamed answer that brought its reader nothing for <paramref name="idle"/>.</summary>
    public Error WentIdle(TimeSpan idle) =>
        Unavailable(LeveeErrors.ProviderUnavailable, $"{Named}'s stream went {idle.TotalSeconds:0.###} s with nothing read.", null);

    /// <summary>An answer the action doesn't read: <paramref name="why"/>, or its status when it says nothing else.</summary>
    public Error Unexpected(HttpStatusCode status, string? why) =>
        Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{Named} was answered {(int)status}{(why is null ? "" : $": {why}")}, which isn't its contract.");

    /// <summary>The vendor refused the call's credential, named by its connection alone: <paramref name="why"/>, or its status when it says nothing else.</summary>
    public Error CredentialRefused(HttpStatusCode status, string? why) =>
        Error.Forbidden(LeveeErrors.ProviderCredentialRefused,
            $"{Named} was answered {(int)status}, refusing {(Request.Connection is { } connection ? $"{connection}'s credential" : "the provider's own credential")}{(why is null ? "" : $": {why}")}.");

    /// <summary>Whether <paramref name="result"/> is the vendor refusing the call's credential.</summary>
    public static bool RefusedCredential<T>(Result<T> result) => !result.IsSuccess && result.Error.Code == LeveeErrors.ProviderCredentialRefused;

    /// <summary>The send this one is sent again after, its credential refused and had afresh: tagged on its span, by that one's call id.</summary>
    public void RetryOf(string call) => Tell(() => Activity?.SetTag("levee.provider.retry_of", call));

    /// <summary>
    /// A body its record wouldn't read, logged by its record and the failure's type alone: the exception's message and path
    /// carry what the body held (a key of a personal dictionary, a value a record's constructor quoted).
    /// </summary>
    public void Unread(Type record, Exception exception) => Tell(() => LogUnread(_log, Provider.Name, Action.Name, record.Name, exception.GetType().Name, Id));

    /// <summary>
    /// How the call ended: its span's failure as the dispatcher's spans say one (its kind and code; a failure isn't a bug, so
    /// the status stays unset), and a log of its code, never its message, which the action may have made of what the vendor
    /// said (a refusal's text, a customer's name in it).
    /// </summary>
    public void Ended<T>(Result<T> result) => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        if (!result.IsSuccess)
        {
            Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(result.Error.Kind));
            Activity?.SetTag(Telemetry.Tag.ErrorCode, result.Error.Code);
            if (result.Error.Code == LeveeErrors.ProviderCredentialRefused)
            {
                Activity?.SetTag("levee.provider.credential_refused", true);
            }
            // Levee's own codes are the vendor failing; an action's own is the vendor answering as it documents (a refusal).
            var level = LeveeErrors.All.Contains(result.Error.Code) ? LogLevel.Warning : LogLevel.Information;
            LogEnded(_log, level, Provider.Name, Action.Name, result.Error.Code, Id, Operation);
        }
    });

    /// <summary>
    /// The vendor answered 401 to the call's <paramref name="token"/> (its client-credentials token, its OAuth grant's): no failure of
    /// the call's, since another is asked for and, where one is had, the request sent once more, as a call of its own.
    /// </summary>
    public void TokenRefused(string token) => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        Activity?.SetTag("levee.provider.token_refused", true);
        Activity?.SetTag("levee.provider.credential_refused", true);
        LogTokenRefused(_log, Provider.Name, Action.Name, token, Id, Operation);
    });

    /// <summary>
    /// The read answered the call's credential refused, and its exchange is asked for another, for one more send as a call
    /// of its own: no failure of this one's.
    /// </summary>
    public void Rehad() => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        Activity?.SetTag("levee.provider.credential_refused", true);
        LogRehad(_log, Provider.Name, Action.Name, Id, Operation);
    });

    /// <summary>A send that never left: the exchange for its credential answered a failure.</summary>
    public static void Unhad(ILogger log, string provider, string action, string code, string? operation) => Tell(() =>
        LogUnhad(log, LeveeErrors.All.Contains(code) ? LogLevel.Warning : LogLevel.Information, provider, action, code, operation ?? "(none)"));

    /// <summary>A consent's callback for an attempt begun under a client or redirect URI the settings no longer name: nothing spent.</summary>
    public static void AttemptMoved(ILogger log, string provider, string connection) => Tell(() => LogAttemptMoved(log, provider, connection));

    /// <summary>A refresh whose caller had left by the time it failed: its claim ended as far as it could, its failure a bug of the exchange's.</summary>
    public static void Unended(ILogger log, string provider, string connection, Exception failure) => Tell(() => LogUnended(log, provider, connection, failure));

    /// <summary>
    /// A send that never left: its <paramref name="token"/> (its client-credentials token, its OAuth grant's) couldn't be had:
    /// the token endpoint failed or refused it, or what it's had from didn't open.
    /// </summary>
    public static void Untokened(ILogger log, string provider, string action, string token, string code, string? operation) => Tell(() =>
        LogUntokened(log, LeveeErrors.All.Contains(code) ? LogLevel.Warning : LogLevel.Information, provider, action, token, code, operation ?? "(none)"));

    /// <summary>
    /// A send that never left: its connection's sealed credential didn't open, or can't be sent. Logged with what the ring
    /// threw, which never holds the credential.
    /// </summary>
    public static void Unopened(ILogger log, Exception? failure, string provider, string action, string connection, string code) => Tell(() =>
        LogUnopened(log, failure, provider, action, connection, code, (AmbientOperation.Current as OperationContext)?.Descriptor.Name ?? "(none)"));

    /// <summary>How many events and bytes of its streamed answer reached its reader, told as its call ends; null where none was handed on.</summary>
    public Func<(long Events, long Bytes)>? Streamed { get; set; }

    /// <summary>
    /// A streamed answer let go of: how many events and bytes reached its reader, and for how long it was read, on its span
    /// and in a log; never an event's data.
    /// </summary>
    public void StreamEnded() => Tell(() =>
    {
        if (Streamed is not { } shape)
        {
            return;
        }
        var (events, bytes) = shape();
        var elapsed = (long)_time.GetElapsedTime(_started).TotalMilliseconds;
        Activity?.SetTag("levee.provider.stream.events", events);
        Activity?.SetTag("levee.provider.stream.bytes", bytes);
        LogStreamEnded(_log, Provider.Name, Action.Name, events, bytes, elapsed, Id, Operation);
    });

    public void Cancelled() => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(ErrorKind.Unavailable));
        Activity?.SetTag(Telemetry.Tag.ErrorCode, LeveeErrors.Cancelled);
    });

    /// <summary>The call ended in a bug (its read's, a handler's), which goes on to the dispatcher: its span says so as the dispatcher's says one.</summary>
    public void Faulted() => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(ErrorKind.Internal));
        Activity?.SetTag(Telemetry.Tag.ErrorCode, LeveeErrors.Internal);
        Activity?.SetTag(Telemetry.Tag.ErrorType, LeveeErrors.Internal);
        Activity?.SetStatus(ActivityStatusCode.Error);
    });

    /// <summary>
    /// What the call tells (its span, its logs), told so that it can't change how the call ended: a sink that throws loses the
    /// line, never the vendor's answer.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A log line never fails the call it tells of.")]
    private static void Tell(Action tell)
    {
        try
        {
            tell();
        }
        catch (Exception)
        {
            // Lost: the call's outcome is what it was.
        }
    }

    private string Named => $"{Provider.Name} {Action.Name}";

    private static Error Unavailable(string code, string message, TimeSpan? wait) =>
        wait is { } after ? Error.Unavailable(code, message, after) : Error.Unavailable(code, message);

    /// <summary>When the vendor says to come back: after a delay, or at a time, which is a delay from now.</summary>
    internal TimeSpan? RetryAfter(RetryConditionHeaderValue? header) =>
        header?.Delta ?? (header?.Date is { } at ? (at - _time.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero) : null);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Provider} {Action} attempt {Attempt} answered {Status} ({Length} bytes) in {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogAnswered(ILogger logger, string provider, string action, int attempt, int status, long? length, long elapsed, string call,
        string operation);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Provider} {Action} attempt {Attempt} answered {Status} ({Length} bytes) by {AnsweredBy} in {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogStoodIn(ILogger logger, string provider, string action, int attempt, int status, long? length, string answeredBy, long elapsed,
        string call, string operation);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Provider} {Action} attempt {Attempt} failed ({Failure}) after {Elapsed} ms, handled by {AnsweredBy} (call {Call}, operation {Operation})")]
    private static partial void LogStoodInFailed(ILogger logger, string provider, string action, int attempt, string failure, long elapsed, string answeredBy,
        string call, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action} attempt {Attempt} failed ({Failure}) after {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogFailed(ILogger logger, string provider, string action, int attempt, string failure, long elapsed, string call, string operation);

    [LoggerMessage(Message = "{Provider} {Action} failed with {Code} (call {Call}, operation {Operation})")]
    private static partial void LogEnded(ILogger logger, LogLevel level, string provider, string action, string code, string call, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action} was answered 401 to {Token}, which is let go: another is asked for, to send once more (call {Call}, operation {Operation})")]
    private static partial void LogTokenRefused(ILogger logger, string provider, string action, string token, string call, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action}'s credential was refused, and its exchange is asked for another for one more send (call {Call}, operation {Operation})")]
    private static partial void LogRehad(ILogger logger, string provider, string action, string call, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action} wasn't sent: {Connection}'s sealed credential answered {Code} (operation {Operation})")]
    private static partial void LogUnopened(ILogger logger, Exception? exception, string provider, string action, string connection, string code, string operation);

    [LoggerMessage(Message = "{Provider} {Action} wasn't sent: its credential's exchange answered {Code} (operation {Operation})")]
    private static partial void LogUnhad(ILogger logger, LogLevel level, string provider, string action, string code, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider}'s consent for {Connection} wasn't finished: it was begun under a client or redirect URI its settings no longer name")]
    private static partial void LogAttemptMoved(ILogger logger, string provider, string connection);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Provider}'s refresh of {Connection}'s grant failed after its caller had left")]
    private static partial void LogUnended(ILogger logger, string provider, string connection, Exception failure);

    [LoggerMessage(Message = "{Provider} {Action} wasn't sent: {Token} wasn't had ({Code}) (operation {Operation})")]
    private static partial void LogUntokened(ILogger logger, LogLevel level, string provider, string action, string token, string code, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action} streamed {Events} events ({Bytes} bytes) in {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogStreamEnded(ILogger logger, string provider, string action, long events, long bytes, long elapsed, string call, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s answer isn't its {Record}: {Failure} (call {Call})")]
    private static partial void LogUnread(ILogger logger, string provider, string action, string record, string failure, string call);
}

/// <summary>
/// One send of an action, across every call made of it (its credential refused and had again is a call of its own): what may
/// leave of it. Once a streamed answer of it opened, the vendor has begun answering it, so nothing of it leaves again,
/// whatever fails after (a handler of the app's, an attempt's timeout, a read that answers its credential refused).
/// </summary>
internal sealed class ProviderSend
{
    private volatile bool _opened;

    /// <summary>What orders its opening, its attempts' ends and its calls' ends against a hand-off starting.</summary>
    public Lock Gate { get; } = new();

    /// <summary>Whether a streamed answer of it opened: its first bytes arrived.</summary>
    public bool Opened => _opened;

    public void Open()
    {
        lock (Gate)
        {
            _opened = true;
        }
    }
}

/// <summary>
/// One attempt of a call: one message Levee's retries make, through the provider's handlers to the wire. What the wire did
/// with it is its own, so a hand-off that ends after a newer attempt began tells this one, never that one.
/// </summary>
internal sealed class ProviderAttempt(int number, long started, Lock gate, CancellationToken token)
{
    public static readonly HttpRequestOptionsKey<ProviderAttempt> Key = new("Levee.Http.ProviderAttempt");

    private int _reached;
    private int _status;
    private int _handoffs;
    private int _wireStatus;
    private string? _wireFailure;
    private bool _devReplayed;
    private Tuple<string, HttpResponseMessage?>? _stoodIn;
    private volatile bool _closed;
    private volatile bool _refusable;

    public int Number => number;

    /// <summary>Its own cancellation: its timeout, the call's and its caller's, as the retries made it.</summary>
    public CancellationToken Token => token;

    /// <summary>When it began, on the call's clock.</summary>
    public long Started => started;

    public bool Closed => _closed;

    /// <summary>
    /// Whether a refusal answering it (a 429) is the vendor's of the one request it sent: .NET's own handler sends a request
    /// again, unseen, when a reused HTTP/1 connection closes under it with nothing of its body begun, so one with no body, or
    /// one whose body waits for a 100 Continue, may have been acted on before the refusal. Over HTTP/2 it sends one again only
    /// where the vendor said it processed none of it.
    /// </summary>
    public bool Refusable => _refusable;

    /// <summary>As it leaves, the request itself told: whatever a handler made of the one its action sent.</summary>
    public void Handing(HttpRequestMessage request) =>
        _refusable = request.Content?.Headers.ContentLength > 0 && !request.Headers.NonValidated.Contains("Expect");

    /// <summary>The attempt carried by a message of the provider's: only Levee's retries make one.</summary>
    public static ProviderAttempt Of(HttpRequestMessage request) =>
        request.Options.TryGetValue(Key, out var attempt)
            ? attempt
            : throw new InvalidOperationException("A provider's HttpClient sends only through its typed client's ProviderClient<T>: take the typed client instead.");

    /// <summary>It ended (answered, failed, or its streamed answer's first bytes read): nothing of it leaves after.</summary>
    public void Close()
    {
        lock (gate)
        {
            _closed = true;
        }
    }

    public int HandOff() => Interlocked.Increment(ref _handoffs);

    public bool Reached => Volatile.Read(ref _reached) == 1;

    public void Leaving() => Volatile.Write(ref _reached, 1);

    public void NeverConnected() => Volatile.Write(ref _reached, 0);

    public int? Status => Volatile.Read(ref _status) is var status and > 0 ? status : null;

    public void Answered(HttpStatusCode status) => Volatile.Write(ref _status, (int)status);

    public int? WireStatus => Volatile.Read(ref _wireStatus) is var status and > 0 ? status : null;

    public void WireAnswered(HttpStatusCode status) => Volatile.Write(ref _wireStatus, (int)status);

    public string? WireFailure => Volatile.Read(ref _wireFailure);

    public void WireFailed(string code) => Volatile.Write(ref _wireFailure, code);

    /// <summary>Development answered it from what a recorded provider kept.</summary>
    public bool DevReplayed { get => Volatile.Read(ref _devReplayed); set => Volatile.Write(ref _devReplayed, value); }

    /// <summary>
    /// What of Levee's answered it in the vendor's place (its stand-in, its capture, Off, Drop, a recording) and the answer it
    /// made, null for a stand-in's timeout; null where the vendor answered.
    /// </summary>
    public (string By, HttpResponseMessage? Answer)? StoodIn
    {
        get => Volatile.Read(ref _stoodIn) is { } stood ? (stood.Item1, stood.Item2) : null;
        set => Volatile.Write(ref _stoodIn, value is var (by, answer) ? Tuple.Create(by, answer) : null);
    }
}

/// <summary>An attempt the call's total timeout stopped at the transport's edge, before anything of it was handed over: its timer hadn't fired.</summary>
internal sealed class CallDueException() : Exception("The call's total timeout passed before the attempt was handed to the transport.");
