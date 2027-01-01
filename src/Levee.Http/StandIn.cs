using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.Http;

/// <summary>
/// What a stand-in is asked: the request its action sent, as it reached the wire, its credentials left out (no header is
/// shown, and a credential's place in the path reads <c>{credential}</c>).
/// </summary>
public sealed class StandInRequest
{
    private readonly ProviderCall _call;

    internal StandInRequest(ProviderCall call, string? scenario)
    {
        _call = call;
        Scenario = scenario;
        var relative = call.Request.Base.MakeRelativeUri(call.Request.Shown).OriginalString;
        var query = relative.IndexOf('?', StringComparison.Ordinal);
        Path = query < 0 ? relative : relative[..query];
        _query = query < 0 ? "" : relative[(query + 1)..];
    }

    private readonly string _query;

    /// <summary>The HTTP method it was sent with: <c>HttpMethod.Delete</c> for a <c>ProviderRequest.Delete</c>.</summary>
    public HttpMethod Method => _call.Request.Method;

    /// <summary>The path under the provider's base address, as the action wrote it (escaped), without its query.</summary>
    public string Path { get; }

    /// <summary>The scenario the run chose, or null for the provider's stand-in.</summary>
    public string? Scenario { get; }

    /// <summary>Which attempt of the call this is, from 1: a retry asks again.</summary>
    public int Attempt => _call.Attempts;

    /// <summary>The query parameter's value, or null where it isn't sent; never a credential's.</summary>
    public string? Query(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (_call.Request.Credential?.Parts.Any(p => p.Name == name) == true)
        {
            return null;
        }
        return _query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => Uri.UnescapeDataString(pair[0]) == name)
            .Select(pair => pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "")
            .FirstOrDefault();
    }

    /// <summary>The body's bytes as it sent them (a document's, <c>ProviderContent.Bytes</c>), or empty for none.</summary>
    public ReadOnlyMemory<byte> Bytes => _call.Request.Body?.Bytes ?? [];

    /// <summary>The <c>Content-Type</c> its body was sent under, or null for none.</summary>
    public string? ContentType => _call.Request.Body is { } body ? body.ContentType ?? $"{body.MediaType}; charset=utf-8" : null;

    /// <summary>A multipart body's parts as it sent them, in order (<c>ProviderContent.Related</c>, <c>FormData</c>); empty for any other body.</summary>
    public IReadOnlyList<SentPart> Parts => SentPart.Of(_call.Request.Body?.ContentType, Bytes.Span, _call.Provider.Wire);

    /// <summary>The body it sent, read on the provider's wire as <typeparamref name="T"/>.</summary>
    public T Body<T>()
        where T : notnull
    {
        var body = _call.Request.Body ?? throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name} sent no body.");
        return JsonSerializer.Deserialize<T>(body.Bytes, _call.Provider.Wire)
            ?? throw new InvalidOperationException($"{_call.Provider.Name} {_call.Action.Name}'s body is null, not {typeof(T).Name}.");
    }
}

/// <summary>A vendor's failure as a stand-in answers it (<see cref="Vendor"/>): sent back through the pipeline as the vendor's would be.</summary>
public sealed class VendorFailure
{
    internal VendorFailure(VendorFailureKind kind, HttpStatusCode status, TimeSpan? retryAfter = null, object? record = null, Type? recordType = null)
    {
        Kind = kind;
        Status = status;
        RetryAfter = retryAfter;
        Record = record;
        RecordType = recordType;
    }

    internal VendorFailureKind Kind { get; }
    internal HttpStatusCode Status { get; }
    internal TimeSpan? RetryAfter { get; }
    internal object? Record { get; }
    internal Type? RecordType { get; }
}

internal enum VendorFailureKind
{
    Status,
    Timeout,
    BadAnswer,
    Recorded,
}

/// <summary>The vendor's failures a stand-in answers with, each what the wire would carry, so the action's own read takes it.</summary>
public static class Vendor
{
    /// <summary>A 404: the action's read says what none means.</summary>
    public static VendorFailure NotFound() => new(VendorFailureKind.Status, HttpStatusCode.NotFound);

    /// <summary>A 429, naming its wait when <paramref name="retryAfter"/> is given: the caller's to keep.</summary>
    public static VendorFailure RateLimited(TimeSpan? retryAfter = null) => new(VendorFailureKind.Status, HttpStatusCode.TooManyRequests, retryAfter);

    /// <summary>No answer: the attempt's timeout ends it, and the provider's retries try again.</summary>
    public static VendorFailure Timeout() => new(VendorFailureKind.Timeout, HttpStatusCode.RequestTimeout);

    /// <summary>A 503 naming no wait: tried again within the call, then the vendor unavailable.</summary>
    public static VendorFailure Down() => new(VendorFailureKind.Status, HttpStatusCode.ServiceUnavailable);

    /// <summary>A 200 whose body isn't what the action reads: the vendor's answer unexpected.</summary>
    public static VendorFailure BadAnswer() => new(VendorFailureKind.BadAnswer, HttpStatusCode.OK);

    /// <summary>The vendor's refusal: <paramref name="status"/>, with its record as the body where the action reads one (a 422's errors).</summary>
    public static VendorFailure Refuses<TRecord>(HttpStatusCode status, TRecord record)
        where TRecord : notnull => new(VendorFailureKind.Status, status, record: record, recordType: typeof(TRecord));

    /// <summary>The vendor's refusal: <paramref name="status"/>, with no body.</summary>
    public static VendorFailure Refuses(HttpStatusCode status) => new(VendorFailureKind.Status, status);

    /// <summary>
    /// Another Levee platform's refusal (<see cref="ProviderAttribute.Platform"/>), as it would answer <paramref name="error"/>:
    /// <c>Vendor.Refuses(Error.NotFound(BillingErrors.CustomerUnknown, "No such customer."))</c>.
    /// </summary>
    public static VendorFailure Refuses(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var problem = ProblemView.From(error, "stand-in");
        return new(VendorFailureKind.Status, (HttpStatusCode)problem.Status, error.RetryAfter, problem, typeof(ProblemView));
    }

    /// <summary>
    /// What <c>dotnet levee dev --record &lt;provider&gt;</c> saved for this request, replayed; nothing saved is refused, saying
    /// how to record it.
    /// </summary>
    public static VendorFailure Recorded() => new(VendorFailureKind.Recorded, HttpStatusCode.OK);
}

/// <summary>
/// A stand-in's answer as the wire carries it: a status and a body the action's own read takes, for an action whose answer
/// Levee can't type from its send (its own read, an SDK's request, a stream).
/// </summary>
public sealed class StandInAnswer
{
    private StandInAnswer(HttpStatusCode status, object? record, Type? recordType, byte[]? body, string? contentType, VendorFailure? failure, bool typed = false)
    {
        Status = status;
        Record = record;
        RecordType = recordType;
        Bytes = body;
        ContentType = contentType;
        Failure = failure;
        Typed = typed;
    }

    internal HttpStatusCode Status { get; }
    internal object? Record { get; }
    internal Type? RecordType { get; }

    /// <summary>A <see cref="StandInAnswer{T}"/>'s value: <c>Unit</c> is no body at a vendor, whose read takes none, and JSON at a platform.</summary>
    internal bool Typed { get; }
    internal byte[]? Bytes { get; }
    internal string? ContentType { get; }
    internal VendorFailure? Failure { get; }

    /// <summary><paramref name="record"/>, one of the vendor's, written on the provider's wire.</summary>
    public static StandInAnswer Json<TRecord>(HttpStatusCode status, TRecord record)
        where TRecord : notnull => new(status, record, typeof(TRecord), null, null, null);

    /// <summary><paramref name="status"/> with no body.</summary>
    public static StandInAnswer Empty(HttpStatusCode status) => new(status, null, null, null, null, null);

    /// <summary>A body as the vendor writes it (an SDK's XML, say), under its media type.</summary>
    public static StandInAnswer Body(HttpStatusCode status, string contentType, byte[] body)
    {
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        ArgumentNullException.ThrowIfNull(body);
        return new(status, null, null, body, contentType, null);
    }

    /// <summary>A 200 of server-sent events, each a frame (<c>event: done\ndata: {}</c>, or a bare JSON data line), in order, then the stream's end.</summary>
    public static StandInAnswer Events(params string[] frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var written = string.Concat(frames.Select(f => (f.Contains("data:", StringComparison.Ordinal) || f.Contains("event:", StringComparison.Ordinal) ? f : $"data: {f}") + "\n\n"));
        return new(HttpStatusCode.OK, null, null, System.Text.Encoding.UTF8.GetBytes(written), "text/event-stream", null);
    }

    public static implicit operator StandInAnswer(VendorFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(failure.Status, null, null, null, null, failure);
    }

    internal static StandInAnswer Of(object? value, Type type) => new(HttpStatusCode.OK, value, type, null, null, null, typed: true);
}

/// <summary>
/// A stand-in's answer to an action whose answer Levee reads as <typeparamref name="T"/> (a vendor's
/// <c>SendAsync&lt;T&gt;(request, ct)</c>, another Levee platform's <c>reply.Answer&lt;T&gt;()</c>): a value, sent as the 200
/// the action reads (a vendor's <c>Unit</c> with no body), or a vendor's failure. A value its conversion can't take (a
/// list typed as its interface, a platform's null) is <see cref="Success"/>'s.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2225", Justification = "Written as a value or a Vendor failure; the conversions are the shape.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "Made from its value, as Result<T> is.")]
public sealed class StandInAnswer<T>
{
    private readonly StandInAnswer _answer;

    private StandInAnswer(StandInAnswer answer) => _answer = answer;

    /// <summary>
    /// <paramref name="value"/> as the answer, null included where the platform's contract takes one:
    /// <c>StandInAnswer&lt;InvoicesView?&gt;.Success(null)</c>. A member that answers <c>null</c> itself answers nothing.
    /// </summary>
    public static StandInAnswer<T> Success(T value) => new(StandInAnswer.Of(value, typeof(T)));

    public static implicit operator StandInAnswer<T>(T value) => Success(value);

    public static implicit operator StandInAnswer<T>(VendorFailure failure) => new(failure);

    public static implicit operator StandInAnswer(StandInAnswer<T> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return answer._answer;
    }
}

/// <summary>
/// A stand-in's answer to another Levee platform's subscription (<c>reply.Items&lt;T&gt;()</c>): its items, then its end
/// or the failure it ended with, written as the platform writes them; or its refusal before it opened
/// (<c>Vendor.Refuses(error)</c>).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2225", Justification = "Written as Of(...) or a Vendor failure; the conversions are the shape.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "Made on its item's type, so a choice's case is written as the choice.")]
public sealed class StandInItems<T>
{
    private readonly T[] _items;
    private readonly Error? _ended;
    private readonly VendorFailure? _refused;

    private StandInItems(T[] items, Error? ended, VendorFailure? refused)
    {
        _items = items;
        _ended = ended;
        _refused = refused;
    }

    /// <summary><paramref name="items"/>, in order, then the subscription's end.</summary>
    public static StandInItems<T> Of(params T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new([.. items], null, null);
    }

    /// <summary>The same items, then <paramref name="error"/> as the platform would end with it, in place of its end.</summary>
    public StandInItems<T> ThenFails(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (_refused is not null)
        {
            throw new InvalidOperationException("A subscription refused before it opened sends nothing after it.");
        }
        return new(_items, error, null);
    }

    public static implicit operator StandInItems<T>(VendorFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new([], null, failure);
    }

    public static implicit operator StandInAnswer(StandInItems<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items._refused is { } refused)
        {
            return refused;
        }
        // Framed as Levee's own endpoint frames a subscription: each item an event of the default type, then its last word.
        var written = new StringBuilder();
        foreach (var item in items._items)
        {
            written.Append("data: ").Append(JsonSerializer.Serialize(item, LeveeJson.Answers)).Append("\n\n");
        }
        written.Append(items._ended is { } ended
            ? $"event: error\ndata: {JsonSerializer.Serialize(ProblemView.From(ended, "stand-in"), LeveeJson.Answers)}\n\n"
            : $"event: {SubscriptionCompleted.Event}\ndata: \n\n");
        return StandInAnswer.Body(HttpStatusCode.OK, "text/event-stream", Encoding.UTF8.GetBytes(written.ToString()));
    }
}

/// <summary>Generated: a project's stand-ins, registered by its generated registration. Never called by hand (LEVEE020).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class StandInRegistry
{
    /// <summary>
    /// <paramref name="standIn"/> as <typeparamref name="TClient"/>'s stand-in (or its <paramref name="scenario"/>), each action
    /// answered by <paramref name="answer"/> from the action's name.
    /// </summary>
    public static void Add<TClient>(IServiceCollection services, Type standIn, string? scenario, Func<object, string, StandInRequest, StandInAnswer?> answer)
        where TClient : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(standIn);
        ArgumentNullException.ThrowIfNull(answer);
        if (services.Any(d => d.ImplementationInstance is StandInRegistration { } held && held.Client == typeof(TClient) && held.Scenario == scenario))
        {
            if (services.Any(d => d.ImplementationInstance is StandInRegistration { } same && same.StandIn == standIn && same.Scenario == scenario))
            {
                // A second root composing the same project registers it again: one registration stands.
                return;
            }
            throw new InvalidOperationException(ProviderDevChecks.StandInTwice.Format(typeof(TClient).Name, scenario is null ? "its stand-in" : $"its scenario '{scenario}'", standIn.Name));
        }
        services.AddSingleton(new StandInRegistration(typeof(TClient), standIn, scenario, answer));
        services.TryAddSingleton(standIn);
    }

    /// <summary>What another Levee platform's subscription was asked with: its <c>input</c> query, as <c>ProviderRequest.Watch</c> writes it.</summary>
    public static TInput WatchInput<TInput>(StandInRequest request)
        where TInput : notnull
    {
        ArgumentNullException.ThrowIfNull(request);
        var input = request.Query("input") ?? throw new InvalidOperationException("The subscription was sent with no input.");
        return JsonSerializer.Deserialize<TInput>(input, LeveeJson.Answers) ?? throw new InvalidOperationException($"The subscription's input is null, not {typeof(TInput).Name}.");
    }
}

/// <summary>One stand-in as registered: for which typed client, which scenario (null: the stand-in), and its generated dispatch.</summary>
internal sealed record StandInRegistration(Type Client, Type StandIn, string? Scenario, Func<object, string, StandInRequest, StandInAnswer?> Answer);
