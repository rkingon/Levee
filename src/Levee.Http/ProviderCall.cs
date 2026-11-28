using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Polly.Timeout;

namespace Levee.Http;

/// <summary>
/// One send of an action, through every attempt the pipeline makes of it: what the retry gate, the attempts' handler and the
/// typed client share, carried on the request. It tells each attempt as an event of the call's span and a log, both under the
/// call's id and the operation it's made in, and maps how the call ended onto Levee's failures.
/// </summary>
internal sealed partial class ProviderCall
{
    public static readonly HttpRequestOptionsKey<ProviderCall> Key = new("Levee.Http.ProviderCall");

    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private int _attempts;

    public ProviderCall(ProviderRegistration provider, ProviderAction action, string? operation, Activity? activity, ILogger log, TimeProvider time)
    {
        Provider = provider;
        Action = action;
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
    public string Operation { get; }
    public string Id { get; }
    public Activity? Activity { get; }
    public int Attempts => Volatile.Read(ref _attempts);

    public int Begin() => Interlocked.Increment(ref _attempts);

    public long Timestamp() => _time.GetTimestamp();

    public void Answered(int attempt, HttpStatusCode status, long since)
    {
        var elapsed = (long)_time.GetElapsedTime(since).TotalMilliseconds;
        Activity?.AddEvent(new ActivityEvent("levee.provider.attempt", tags: new ActivityTagsCollection
        {
            ["levee.provider.attempt"] = attempt,
            ["http.response.status_code"] = (int)status,
            ["levee.provider.elapsed_ms"] = elapsed,
        }));
        LogAnswered(_log, Provider.Name, Action.Name, attempt, (int)status, elapsed, Id, Operation);
    }

    public void Failed(int attempt, Exception failure, long since)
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
    }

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
    /// A send that ended in an exception the call can name: not reached (its name, its connection, its TLS or its proxy's
    /// tunnel failed, each before a byte of the request is written), or ended after it may have reached the vendor (a timeout,
    /// an answer cut off). Anything else is a bug, thrown.
    /// </summary>
    public Error? Failure(Exception exception) => exception switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError } e =>
            Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} couldn't reach {Provider.Name}: {e.HttpRequestError}.", null),
        TimeoutRejectedException or OperationCanceledException when Attempts == 0 =>
            Unavailable(LeveeErrors.ProviderUnavailable, $"{Named} ran out of time before it was sent.", null),
        TimeoutRejectedException or OperationCanceledException => MaybeReached($"{Named} didn't answer in time.", null),
        HttpRequestException e => MaybeReached($"{Named}'s exchange with {Provider.Name} broke off: {e.HttpRequestError}.", null),
        IOException => MaybeReached($"{Named}'s answer from {Provider.Name} broke off.", null),
        _ => null,
    };

    /// <summary>An answer the action doesn't read: <paramref name="why"/>, or its status when it says nothing else.</summary>
    public Error Unexpected(HttpStatusCode status, string? why) =>
        Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, $"{Named} was answered {(int)status}{(why is null ? "" : $": {why}")}, which isn't its contract.");

    /// <summary>
    /// A body its record wouldn't read, logged by what's safe to say of it: the exception's type and where it broke, the keys
    /// the vendor's data chose masked. Never the exception itself, whose message and path carry what the body held (a key of
    /// a personal dictionary, a value a record's constructor quoted).
    /// </summary>
    public void Unread(Type record, Exception exception) =>
        LogUnread(_log, Provider.Name, Action.Name, record.Name, exception.GetType().Name,
            exception is JsonException { Path: { } path } ? ProviderPaths.Masked(path, record, Provider.Wire) : "$", Id);

    /// <summary>
    /// How the call ended: its span's failure as the dispatcher's spans say one (its kind and code; a failure isn't a bug, so
    /// the status stays unset), a warning for a failure, and what was sent and read, redacted, for debugging.
    /// </summary>
    public void Ended<T>(Result<T> result, ProviderRequest request, ProviderReply? reply)
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        if (!result.IsSuccess)
        {
            Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(result.Error.Kind));
            Activity?.SetTag(Telemetry.Tag.ErrorCode, result.Error.Code);
            // Levee's own codes are the vendor failing; an action's own is the vendor answering as it documents (a refusal).
            var level = LeveeErrors.All.Contains(result.Error.Code) ? LogLevel.Warning : LogLevel.Information;
            LogEnded(_log, level, Provider.Name, Action.Name, result.Error.Code, result.Error.Message, Id, Operation);
        }
        if (_log.IsEnabled(LogLevel.Debug))
        {
            var sent = Redacted(() => request.Redacted(Provider.Wire));
            var read = Redacted(() => reply?.Redacted());
            LogExchanged(_log, Provider.Name, Action.Name, sent, read, Id);
        }
    }

    /// <summary>A record redacted for the log, or that it couldn't be: a log line never fails the call it tells of.</summary>
    private static string Redacted(Func<string?> redact)
    {
        try
        {
            return redact() ?? "nothing";
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            return "[unredactable]";
        }
    }

    public void Cancelled()
    {
        Activity?.SetTag("levee.provider.attempts", Attempts);
        Activity?.SetTag(Telemetry.Tag.ErrorKind, OneKind.Name(ErrorKind.Unavailable));
        Activity?.SetTag(Telemetry.Tag.ErrorCode, LeveeErrors.Cancelled);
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

    [LoggerMessage(Message = "{Provider} {Action} failed with {Code}: {Reason} (call {Call}, operation {Operation})")]
    private static partial void LogEnded(ILogger logger, LogLevel level, string provider, string action, string code, string reason, string call, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} {Action}'s answer isn't its {Record}: {Failure} at {At} (call {Call})")]
    private static partial void LogUnread(ILogger logger, string provider, string action, string record, string failure, string at, string call);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Provider} {Action} sent {Sent} and read {Read} (call {Call})")]
    private static partial void LogExchanged(ILogger logger, string provider, string action, string sent, string read, string call);
}
