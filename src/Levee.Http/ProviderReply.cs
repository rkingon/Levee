using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// A vendor's answer, handed to its action to read: whatever Levee doesn't answer itself (a rate limit, a refusal for now, a
/// 5xx). Its body is read into one of the vendor's records, never as text, so the record is what the vendor is held to; a
/// document that's no record (a PDF, an image) is read as its bytes, held to its media type.
/// </summary>
public sealed class ProviderReply
{
    private readonly ProviderCall _call;
    private readonly HttpResponseMessage _response;
    private readonly byte[]? _body;

    internal ProviderReply(ProviderCall call, HttpResponseMessage response, byte[] body)
    {
        _call = call;
        _response = response;
        _body = body;
    }

    /// <summary>A streamed call's 2xx, its body still arriving: taken with <see cref="Open"/>, never read whole.</summary>
    internal ProviderReply(ProviderCall call, HttpResponseMessage response)
    {
        _call = call;
        _response = response;
    }

    /// <summary>The answer the read took to read as it arrives, which ends its call as it's read to its end, fails or is disposed; null where none was.</summary>
    internal OpenAnswer? Opened { get; private set; }

    /// <summary>
    /// A streamed call's answer, taken by its read to hand on still arriving: its call isn't ended as the send returns but as
    /// the answer is read to its end, fails or is disposed, whoever holds it (its <see cref="OpenAnswer.Response"/> alone).
    /// </summary>
    internal OpenAnswer Open()
    {
        if (_body is not null || Opened is not null)
        {
            throw new InvalidOperationException(Opened is null
                ? $"{_call.Provider.Name} {_call.Action.Name}'s answer is read whole: only a streamed call's 2xx is opened."
                : $"{_call.Provider.Name} {_call.Action.Name}'s answer is opened once.");
        }
        return Opened = new OpenAnswer(_response);
    }

    public HttpStatusCode Status => _response.StatusCode;

    /// <summary>
    /// A streamed send's 2xx as its server-sent events, each event's data read as <typeparamref name="TEvent"/>, one of the
    /// vendor's records, as it arrives. An answer that isn't <c>text/event-stream</c> is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>.
    /// </summary>
    public Result<ProviderStream<TEvent>> Events<TEvent>()
        where TEvent : notnull
    {
        VendorRecords.Hold(typeof(TEvent));
        return Events(e => e.Read<TEvent>());
    }

    /// <summary>
    /// A streamed send's 2xx as its server-sent events, each handed to <paramref name="read"/> as it arrives, which answers an
    /// <see cref="EventRead{TEvent}"/>: an event's data read into one of the vendor's records and mapped,
    /// <see cref="ProviderEvent.Skip"/> for one it passes over, <see cref="ProviderEvent.End"/> for the answer's last word, or a
    /// failure. With <paramref name="endsWithEvent"/>, the vendor always ends its answer with that event, so one that stops
    /// before it was cut off (<see cref="LeveeErrors.ProviderUnavailable"/>).
    /// </summary>
    public Result<ProviderStream<TEvent>> Events<TEvent>(Func<ProviderEvent, EventRead<TEvent>> read, bool endsWithEvent = false)
    {
        ArgumentNullException.ThrowIfNull(read);
        // A whole send's answer is refused by Open, as the bug it is; a streamed one that isn't events is the vendor's.
        if (_body is null && !string.Equals(_response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            return Unexpected("its body isn't server-sent events (text/event-stream)");
        }
        return new ProviderStream<TEvent>(_call, Open(), read, endsWithEvent);
    }

    /// <summary>The first value of a header the vendor sent (a <c>Location</c>, its request's id), or null.</summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _response.Headers.TryGetValues(name, out var values) || _response.Content.Headers.TryGetValues(name, out values)
            ? values.FirstOrDefault()
            : null;
    }

    /// <summary>
    /// The body as <typeparamref name="T"/>, one of the vendor's records, read by the provider's strict wire, so the record is
    /// its schema: a body that isn't one (a required member missing, a null the record doesn't allow, what isn't JSON) is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. <see cref="Unit"/> reads nothing, whatever was sent.
    /// </summary>
    public Result<T> Read<T>()
        where T : notnull
    {
        if (typeof(T) == typeof(Unit))
        {
            return (T)(object)Unit.Value;
        }
        VendorRecords.Hold(typeof(T));
        var body = _body ?? throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name}'s answer is streamed: its read takes it as it arrives, never whole.");
        var value = VendorRecords.Read(body, typeof(T), _call.Provider.Wire, out var refused);
        // What refused it was thrown by what the vendor sent, and its message and path may quote it: no body is logged, so
        // neither is that. The caller hears only that it wasn't read, and the log its record and the failure's type.
        if (refused is not null)
        {
            _call.Unread(typeof(T), refused);
            return Unexpected($"its body isn't {typeof(T).Name}");
        }
        if (value is null)
        {
            return Unexpected($"its body is null, not {typeof(T).Name}");
        }
        return (T)value;
    }

    /// <summary>
    /// What an operation of another Levee platform's (<see cref="ProviderAttribute.Platform"/>) answered: a 2xx as its result,
    /// whatever the contract language has at its root (a record, a list, a value), and anything else as the failure the
    /// platform said, its code, kind, fields and wait kept, for the adapter to put in the app's own words
    /// (<see cref="PlatformRefusals.MapRefusals{T}"/>). An answer that's neither is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. What Levee answers itself is never read here: a 429 is
    /// <see cref="LeveeErrors.ProviderRateLimited"/>, a 5xx <see cref="LeveeErrors.ProviderUnavailable"/>, and a credential
    /// refused twice <see cref="LeveeErrors.ProviderCredentialRefused"/>.
    /// </summary>
    /// <param name="nulls">
    /// Where the result takes null at every depth (<c>!&lt;?&gt;</c>: a list whose items may be null), which
    /// <typeparamref name="T"/> alone loses for a reference; unset, its own place takes none and a reference below it may.
    /// </param>
    public Result<T> Answer<T>(string? nulls = null)
    {
        Platformed<T>(nameof(Answer));
        var body = _body ?? throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name}'s answer is streamed: a subscription's items are read with reply.Items<YourItem>().");
        if ((int)Status is < 200 or >= 300)
        {
            return PlatformWire.Problem(body) is { } problem
                ? PlatformWire.Said(_call, problem, (int)Status, _call.RetryAfter(_response.Headers.RetryAfter), Unexpected)
                : Unexpected();
        }
        return PlatformWire.Read<T>(_call, body, PlatformWire.NullsOf<T>(nulls), Unexpected);
    }

    /// <summary>
    /// The items of another Levee platform's subscription as they arrive, sent as <see cref="ProviderRequest.Watch{TInput}"/>
    /// with <c>StreamAsync</c>: the platform's own events passed over (its keepalives, a resumable stream's marks), its failure
    /// ending the stream with the code it said, and one that stops before the platform says it's done cut off
    /// (<see cref="LeveeErrors.ProviderUnavailable"/>). A refusal before it opened is read as <see cref="Answer{T}"/> reads one,
    /// and what Levee answers itself there (a 429, a 5xx) it answers itself as the stream's failure too.
    /// </summary>
    /// <param name="nulls">Where an item takes null, as <see cref="Answer{T}"/> takes it.</param>
    public Result<ProviderStream<T>> Items<T>(string? nulls = null)
    {
        Platformed<T>(nameof(Items));
        if ((int)Status is < 200 or >= 300)
        {
            return Answer<Unit>() is { IsSuccess: false } refused ? refused.Error : Unexpected();
        }
        var held = PlatformWire.NullsOf<T>(nulls);
        return Events<T>(e => e.Name switch
        {
            "message" => e.Item<T>(held),
            "error" => e.Problem(),
            SubscriptionCompleted.Event => e.End(),
            _ => e.Skip(),
        }, endsWithEvent: true);
    }

    private void Platformed<T>(string read)
    {
        if (!_call.Provider.Platform)
        {
            throw new InvalidOperationException(ProviderChecks.PlatformRead.Format(_call.Provider.Name, _call.Action.Name, $"reply.{read}"));
        }
        if (OperationCatalog.Unreadable(typeof(T)) is { } outside)
        {
            throw new InvalidOperationException(ProviderChecks.PlatformUnheld.Format(_call.Provider.Name, _call.Action.Name, $"reply.{read}<{typeof(T).Name}>", outside));
        }
    }

    /// <summary>
    /// The body as the vendor sent it, a document or an image that's no record, held to <paramref name="expectedMediaType"/> (a bare
    /// <c>type/subtype</c>, <c>application/pdf</c>): an answer of another media type, or none, is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. Read whole within <see cref="ProviderOptions.MaxAnswerBytes"/>,
    /// only by an <see cref="Acts.Reads"/> action sent whole: read by another, it's <see cref="LeveeErrors.ProviderUnexpectedResponse"/>
    /// with its fix, the action's own misuse. An <paramref name="expectedMediaType"/> that isn't one type and subtype (a
    /// wildcard, a parameter) is thrown. A JSON body the app reads is one of the vendor's records, <see cref="Read{T}"/>;
    /// bytes are for one it keeps as sent.
    /// </summary>
    public Result<byte[]> Bytes(string expectedMediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedMediaType);
        if (!MediaTypeHeaderValue.TryParse(expectedMediaType, out var parsed) || parsed.MediaType != expectedMediaType || parsed.MediaType.Contains('*', StringComparison.Ordinal))
        {
            throw new ArgumentException($"A body is read as one media type, written type/subtype with no parameters (application/pdf): {expectedMediaType}.", nameof(expectedMediaType));
        }
        // Not conflict: an inbound delivery retries that as the store's race, sending again.
        if (_call.Action.Acts != Acts.Reads)
        {
            return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ProviderChecks.BytesOfAChange.Format(_call.Provider.Name, _call.Action.Name, _call.Action.Acts));
        }
        if (_call.Answer.Streamed || _body is not { } body)
        {
            return Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ProviderChecks.BytesOfAStream.Format(_call.Provider.Name, _call.Action.Name));
        }
        // Read raw: the typed header shows one value of several sent, and a body named two types is held to neither.
        var sent = _response.Content.Headers.NonValidated.TryGetValues("Content-Type", out var named) && named.Count == 1
            && MediaTypeHeaderValue.TryParse(named.ToString(), out var type) ? type.MediaType : null;
        return string.Equals(sent, parsed.MediaType, StringComparison.OrdinalIgnoreCase)
            ? body
            : Unexpected(sent is null ? $"its body names no one media type, not {parsed.MediaType}" : $"its body is {sent}, not {parsed.MediaType}");
    }

    /// <summary>
    /// <paramref name="value"/>, one of the vendor's records or null, answered and kept for <paramref name="time"/>: asked
    /// again within it, the action sends nothing. For a "none" the vendor says in its own way (a 404, a 200 that says it found
    /// nothing), kept for as long as it stays true. Only in a read of an action marked <c>Keeps = true</c> (LEVEE291).
    /// </summary>
    public Kept<T> KeepFor<T>(T value, TimeSpan time)
    {
        if (_call.Action.Kept is null)
        {
            throw new InvalidOperationException(KeptChecks.KeptKeepForUnkept.Format(_call.Provider.Name, _call.Action.Name));
        }
        if (value is not null)
        {
            VendorRecords.Hold(value.GetType());
        }
        return new(value, KeptTime.Held(time));
    }

    /// <summary>
    /// The answer isn't one the action reads (a status it doesn't expect, a record its values break):
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>, which repeating can't help.
    /// </summary>
    public Error Unexpected(string? why = null) => _call.Unexpected(Status, why);

    /// <summary>
    /// The vendor refused the credential the call was sent with (a 401 for a key it doesn't know, a 403 for a client it
    /// disabled, as its documentation says): <see cref="LeveeErrors.ProviderCredentialRefused"/>, never transient, the
    /// call's span and its billed send's record saying so. Where the request's credential is had by an exchange
    /// (<see cref="ProviderRequest.WithCredential(ProviderCredentialExchange)"/>), it's had again and the request sent once
    /// more, which this read then reads.
    /// </summary>
    public Error CredentialRefused(string? why = null) => _call.CredentialRefused(Status, why);

    /// <summary>
    /// The answer as a response of its own, to hand back to the vendor's SDK that made the request: its status, its headers and
    /// the body read whole within the attempt, so its call has ended once the SDK reads it.
    /// </summary>
    internal HttpResponseMessage Handed()
    {
        var body = _body ?? throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name}'s answer is streamed: an SDK is handed one read whole.");
        var handed = new HttpResponseMessage(_response.StatusCode)
        {
            ReasonPhrase = _response.ReasonPhrase,
            Version = _response.Version,
            Content = new ByteArrayContent(body),
        };
        foreach (var (name, values) in _response.Headers)
        {
            handed.Headers.TryAddWithoutValidation(name, values);
        }
        foreach (var (name, values) in _response.Content.Headers)
        {
            handed.Content.Headers.TryAddWithoutValidation(name, values);
        }
        // Read only once the body was: a checksum the vendor sends after it is the SDK's to check.
        foreach (var (name, values) in _response.TrailingHeaders)
        {
            handed.TrailingHeaders.TryAddWithoutValidation(name, values);
        }
        return handed;
    }
}

/// <summary>
/// What holds an answer handed on and judges how it ended (a stream of events, whose last event may be refused after its last
/// byte): handed the call's end, it answers what the content's own ends are told to instead.
/// </summary>
internal interface IHoldsAnswer
{
    Action<AnswerEnd> HandedOn(Action<AnswerEnd> ending);
}

/// <summary>
/// A vendor's answer handed on while it still arrives (a stream read as it comes, an SDK's response): its status, its
/// headers, and its body, capped as it's read. Disposing it, or its <see cref="Response"/>, ends its call.
/// </summary>
internal sealed class OpenAnswer(HttpResponseMessage response) : IDisposable
{
    private Stream? _body;

    public HttpStatusCode Status => response.StatusCode;

    /// <summary>What holds it, where that's no <see cref="OpenAnswer"/> itself: handed on only as what the read answers.</summary>
    public IHoldsAnswer? Holder { get; set; }

    /// <summary>The response itself, for a holder that hands one on: disposing it ends the call as disposing this does.</summary>
    public HttpResponseMessage Response => response;

    /// <summary>The body as it arrives, read once.</summary>
    public Stream Body => _body ??= response.Content.ReadAsStream();

    /// <summary>
    /// Ends its call failed by <paramref name="cause"/>, the holder's own reason it stops reading (its idle timeout, as a
    /// <see cref="Polly.Timeout.TimeoutRejectedException"/>), told before it cancels the read, which would end it cancelled.
    /// </summary>
    public void Fail(Exception cause) => ((CappedContent)response.Content).Fail(cause);

    /// <summary>How many bytes of it have been read.</summary>
    public long Read => ((CappedContent)response.Content).ReadSoFar;

    public void Dispose() => response.Dispose();
}
