using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// One send of an action, through every attempt the pipeline makes of it: what the retry gate, the handler at the wire and
/// the typed client share, carried on each attempt's message. It knows how far the exchange got, so a failure is classified
/// by what may have reached the vendor; tells each attempt as an event of the call's span and a log, both under the call's
/// id and the operation it's made in; and maps how the call ended onto Levee's failures.
/// </summary>
internal sealed partial class ProviderCall
{
    public static readonly HttpRequestOptionsKey<ProviderCall> Key = new("Levee.Http.ProviderCall");

    private const int Unsent = 0;
    private const int Sending = 1;
    private const int HeadersRead = 2;

    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private int _attempts;
    private int _exchange;
    private (byte[] Body, Type Record)? _read;

    public ProviderCall(ProviderRegistration provider, ProviderAction action, ProviderSnapshot request, string? operation, Activity? activity, ILogger log,
        TimeProvider time)
    {
        Provider = provider;
        Action = action;
        Request = request;
        Operation = operation ?? "(none)";
        Activity = activity;
        _log = log;
        _time = time;
        Id = activity?.SpanId.ToHexString() ?? ActivitySpanId.CreateRandom().ToHexString();
        activity?.SetTag("levee.provider", provider.Name);
        activity?.SetTag("levee.provider.action", action.Name);
        activity?.SetTag("levee.provider.call", Id);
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

    /// <summary>The call a message of the provider's carries: only a typed client sends through the provider's client.</summary>
    public static ProviderCall Of(HttpRequestMessage request) =>
        request.Options.TryGetValue(Key, out var call)
            ? call
            : throw new InvalidOperationException("A provider's HttpClient sends only through its typed client's ProviderClient<T>: take the typed client instead.");

    /// <summary>An attempt leaving for the wire: from here, whether it reached the vendor isn't known.</summary>
    public int Begin()
    {
        Volatile.Write(ref _exchange, Sending);
        return Interlocked.Increment(ref _attempts);
    }

    /// <summary>The vendor answered (its status and headers): whatever fails after, it had the request.</summary>
    public void Reached() => Volatile.Write(ref _exchange, HeadersRead);

    public long Timestamp() => _time.GetTimestamp();

    public void Answered(int attempt, HttpStatusCode status, long since) => Tell(() =>
    {
        var elapsed = (long)_time.GetElapsedTime(since).TotalMilliseconds;
        Activity?.AddEvent(new ActivityEvent("levee.provider.attempt", tags: new ActivityTagsCollection
        {
            ["levee.provider.attempt"] = attempt,
            ["http.response.status_code"] = (int)status,
            ["levee.provider.elapsed_ms"] = elapsed,
        }));
        LogAnswered(_log, Provider.Name, Action.Name, attempt, (int)status, elapsed, Id, Operation);
    });

    public void Failed(int attempt, Exception failure, long since) => Tell(() =>
    {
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
        LogFailed(_log, Provider.Name, Action.Name, attempt, kind, elapsed, Id, Operation);
    });

    /// <summary>The statuses Levee answers itself, from the status and headers alone: the action never reads their bodies.</summary>
    public static bool AnswersItself(HttpStatusCode status) => (int)status is 429 or 408 or >= 500;

    /// <summary>
    /// What Levee answers itself, before the action reads anything. A rate limit (429) and a request the server never had
    /// whole (408) did nothing at the vendor, so they're transient for any action. Anything else of the server's (a 503
    /// included: a vendor or a gateway may answer it after the write took effect) may have done anything, so it's transient
    /// only when the action is safe to repeat.
    /// </summary>
    public Error? Refused(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var wait = RetryAfter(response.Headers.RetryAfter);
        return status switch
        {
            429 => Unavailable(LeveeErrors.ProviderRateLimited, $"{Named} was refused by {Provider.Name}'s rate limit.", wait),
            408 => Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} wasn't received whole by {Provider.Name} (408).", wait),
            >= 500 => MaybeReached($"{Named} failed at {Provider.Name} ({status}).", wait),
            _ => null,
        };
    }

    /// <summary>
    /// A send that ended in an exception the call can name, by how far its exchange got. Before an attempt left (a handler
    /// of the provider's failing, the total timeout spent in a wait), nothing was sent. Leaving, a failure of its name, its
    /// connection, its TLS or its proxy's tunnel is one before a byte of it was written. Anything else once it left (a
    /// timeout, an exchange broken off, its answer's body cut off after the vendor answered) may have reached the vendor,
    /// as has an attempt a handler between sent again. Anything else is a bug, thrown.
    /// </summary>
    public Error? Failure(Exception exception) => (Volatile.Read(ref _exchange), exception) switch
    {
        (_, ProviderResent) => Resent(),
        (Unsent, TimeoutRejectedException or OperationCanceledException or HttpRequestException) =>
            Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} wasn't sent: {(exception is HttpRequestException ? "a handler of its provider's failed" : "it ran out of time")}.", null),
        (Sending, HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError } e) =>
            Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} couldn't reach {Provider.Name}: {e.HttpRequestError}.", null),
        (_, TimeoutRejectedException or OperationCanceledException) => MaybeReached($"{Named} didn't answer in time.", null),
        (_, HttpRequestException e) => MaybeReached($"{Named}'s exchange with {Provider.Name} broke off: {e.HttpRequestError}.", null),
        (_, IOException) => MaybeReached($"{Named}'s answer from {Provider.Name} broke off.", null),
        _ => null,
    };

    /// <summary>
    /// An attempt a handler between Levee's sent again (an app's retry policy, which can't be told what the action declares):
    /// the repeat never left, and what the first did isn't known to the call.
    /// </summary>
    private Error Resent()
    {
        Tell(() => LogResent(_log, Provider.Name, Action.Name, Id));
        return MaybeReached($"{Named} was sent again by a handler of its provider's, and the repeat was refused.", null);
    }

    /// <summary>An answer the action doesn't read: <paramref name="why"/>, or its status when it says nothing else.</summary>
    public Error Unexpected(HttpStatusCode status, string? why) =>
        Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{Named} was answered {(int)status}{(why is null ? "" : $": {why}")}, which isn't its contract.");

    /// <summary>A body read into <paramref name="record"/>: what the log keeps of the answer, redacted from the bytes that were read.</summary>
    public void Read(byte[] body, Type record) => _read = (body, record);

    /// <summary>
    /// A body its record wouldn't read, logged by what's safe to say of it: the exception's type and where it broke, the keys
    /// the vendor's data chose masked. Never the exception itself, whose message and path carry what the body held (a key of
    /// a personal dictionary, a value a record's constructor quoted).
    /// </summary>
    public void Unread(Type record, Exception exception) => Tell(() =>
        LogUnread(_log, Provider.Name, Action.Name, record.Name, exception.GetType().Name,
            exception is JsonException { Path: { } path } ? ProviderPaths.Masked(path, record, Provider.Wire) : "$", Id));

    /// <summary>
    /// How the call ended: its span's failure as the dispatcher's spans say one (its kind and code; a failure isn't a bug, so
    /// the status stays unset), a log of its code, and what was sent and read, redacted, for debugging. Never the failure's
    /// message, which the action may have made of what the vendor said (a refusal's text, a customer's name in it).
    /// </summary>
    public void Ended<T>(Result<T> result) => Tell(() =>
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        if (!result.IsSuccess)
        {
            Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(result.Error.Kind));
            Activity?.SetTag(Telemetry.Tag.ErrorCode, result.Error.Code);
            // Levee's own codes are the vendor failing; an action's own is the vendor answering as it documents (a refusal).
            var level = LeveeErrors.All.Contains(result.Error.Code) ? LogLevel.Warning : LogLevel.Information;
            LogEnded(_log, level, Provider.Name, Action.Name, result.Error.Code, Id, Operation);
        }
        if (_log.IsEnabled(LogLevel.Debug))
        {
            var sent = Redacted(() => Request.Redacted(Provider.Wire));
            var read = Redacted(() => _read is { } r ? LeveeJson.RedactWritten(r.Body, r.Record, Provider.Wire) : null);
            LogExchanged(_log, Provider.Name, Action.Name, sent, read, Id);
        }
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

    /// <summary>A record redacted for the log, or that it couldn't be.</summary>
    private static string Redacted(Func<string?> redact)
    {
        try
        {
            return redact() ?? "nothing";
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return "[unredactable]";
        }
    }

    /// <summary>
    /// What the call tells (its span, its logs), told so that it can't change how the call ended: a sink that throws, or a
    /// redaction that fails, loses the line, never the vendor's answer, which a caller retrying would otherwise send again.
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

    /// <summary>Repeating it is safe, so it's worth trying again; otherwise whether it happened isn't known, so it mustn't be.</summary>
    private Error MaybeReached(string message, TimeSpan? wait) =>
        Action.SafeToRepeat
            ? Unavailable(LeveeErrors.ProviderUnavailable, message, wait)
            : Error.Conflict(LeveeErrors.ProviderOutcomeUnknown, $"{message} {Action.Name} isn't safe to repeat, so it isn't tried again: whether it happened isn't known.");

    private static Error Unavailable(string code, string message, TimeSpan? wait) =>
        wait is { } after ? Error.Unavailable(code, message, after) : Error.Unavailable(code, message);

    /// <summary>When the vendor says to come back: after a delay, or at a time, which is a delay from now.</summary>
    private TimeSpan? RetryAfter(RetryConditionHeaderValue? header) =>
        header?.Delta ?? (header?.Date is { } at ? (at - _time.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero) : null);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action} attempt {Attempt} answered {Status} in {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogAnswered(ILogger logger, string provider, string action, int attempt, int status, long elapsed, string call, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} {Action} attempt {Attempt} failed ({Failure}) after {Elapsed} ms (call {Call}, operation {Operation})")]
    private static partial void LogFailed(ILogger logger, string provider, string action, int attempt, string failure, long elapsed, string call, string operation);

    [LoggerMessage(Message = "{Provider} {Action} failed with {Code} (call {Call}, operation {Operation})")]
    private static partial void LogEnded(ILogger logger, LogLevel level, string provider, string action, string code, string call, string operation);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Provider} {Action} was sent again by a handler between Levee's, and the repeat was refused (call {Call}). "
        + "Fix: take the handler that retries off the provider's client; a policy added to every client (ConfigureHttpClientDefaults) is added only to the clients that want it")]
    private static partial void LogResent(ILogger logger, string provider, string action, string call);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s answer isn't its {Record}: {Failure} at {At} (call {Call})")]
    private static partial void LogUnread(ILogger logger, string provider, string action, string record, string failure, string at, string call);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Provider} {Action} sent {Sent} and read {Read} (call {Call})")]
    private static partial void LogExchanged(ILogger logger, string provider, string action, string sent, string read, string call);
}

/// <summary>An attempt's message sent again by a handler between Levee's: refused before it leaves.</summary>
internal sealed class ProviderResent(string message) : InvalidOperationException(message);
