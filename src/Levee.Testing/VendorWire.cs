using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;

namespace Levee.Testing;

/// <summary>
/// One provider's wire, faked: its primary handler, beneath everything production runs above it (the typed client, Levee's
/// timeouts and retries, the provider's own handlers, the record's reading, the adapter's mapping). Each send it's handed
/// takes the next answer the test queued, in order, and is kept to assert. A send with no answer left is thrown, never
/// answered: an answer that repeated unasked would stand in for a send nobody meant (a retry the test didn't count, a
/// billed action sent twice), and the test would pass on an answer queued for another. One that's to repeat says so,
/// <see cref="EveryTime"/>.
/// </summary>
public sealed class VendorWire
{
    private readonly Lock _lock = new();
    private readonly Queue<Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    private readonly List<VendorSend> _sent = [];
    private Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>>? _last;
    private Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>>? _every;

    private volatile bool _background;
    private IServiceProvider? _host;

    internal VendorWire(string provider) => Provider = provider;

    /// <summary>Whether this Host polls its sources on their schedule, as told during composition: held for the test to drive otherwise.</summary>
    internal bool Background => _background;

    /// <summary>The Host the wire is faked in, as it starts: what a driven poll runs in.</summary>
    internal void Attach(IServiceProvider host) => _host = host;

    /// <summary>
    /// This Host polls its sources on their schedule after all, each poll taking the next answer queued here, for a fixture of its
    /// own whose tests share the poll's answers (<c>EveryTime()</c> on its page). Told during composition, where the schedule is made.
    /// </summary>
    public VendorWire PollsInBackground()
    {
        _background = true;
        return this;
    }

    /// <summary>
    /// One poll of <paramref name="connection"/> by <paramref name="source"/>, now: its lease, the vendor's read as the connection
    /// (answered as this test queued it), and its page kept with its cursor. What it keeps is processed on the Host's worker as a
    /// webhook's delivery is, so the test waits for what that commits. A Host with a faked wire polls only when a test says so.
    /// </summary>
    public Task<InboundPollEnd> PollAsync(string source, Guid connection, CancellationToken ct) => PollAsync(source, connection, null, null, ct);

    /// <summary>
    /// One poll of <paramref name="connection"/> of the root named <paramref name="root"/> (null: the source's only root), whole or
    /// its <paramref name="child"/> (null: whole), now, as the source's poll job runs it: <see cref="InboundPollEnd.Gone"/>, with no
    /// vendor read, for a root, connection or child that isn't one now.
    /// </summary>
    public async Task<InboundPollEnd> PollAsync(string source, Guid connection, string? root, string? child, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var host = _host ?? throw new InvalidOperationException(TestingChecks.WirePollUnstarted.Format(Provider, source));
        var driver = host.GetService<IInboundDriver>() ?? throw new InvalidOperationException(TestingChecks.InboundUncomposed.Format(source));
        var polled = host.GetServices<InboundSource>().FirstOrDefault(s => s.Name == source && s.Options.Poll is not null)
            ?? throw new InvalidOperationException(TestingChecks.WirePollUnknown.Format(source,
                string.Join(", ", host.GetServices<InboundSource>().Where(s => s.Options.Poll is not null).Select(s => s.Name)) is { Length: > 0 } named ? named : "none"));
        return await driver.PollAsync(polled, connection, root, child, ct) switch
        {
            PollEnd.Accepted => InboundPollEnd.Kept,
            PollEnd.Gone => InboundPollEnd.Gone,
            PollEnd.Held => InboundPollEnd.Held,
            PollEnd.Lapsed => InboundPollEnd.Lapsed,
            PollEnd.Failed => InboundPollEnd.Failed,
            PollEnd.Refused => InboundPollEnd.Refused,
            _ => InboundPollEnd.Lost,
        };
    }

    /// <summary>The provider it's the wire of, as its typed client's <c>[Provider("name")]</c> names it.</summary>
    internal string Provider { get; }

    /// <summary>Every send it was handed, oldest first: each attempt of each call, as it reached the wire.</summary>
    public IReadOnlyList<VendorSend> Sent
    {
        get
        {
            lock (_lock)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>
    /// The next send is answered <paramref name="status"/> with no body (a 5xx, a 429, a 204), <paramref name="retryAfter"/>
    /// as its <c>Retry-After</c> in seconds, and any other headers the vendor answers with.
    /// </summary>
    public VendorWire Answers(HttpStatusCode status, TimeSpan? retryAfter = null, IReadOnlyDictionary<string, string>? headers = null) =>
        Queue(status, null, retryAfter, headers);

    /// <summary>The next send is answered <paramref name="status"/> with one of the vendor's records, written as the provider's wire writes it.</summary>
    public VendorWire Answers<TRecord>(HttpStatusCode status, TRecord record)
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(record);
        VendorRecords.Hold(typeof(TRecord));
        return Queue((call, _) => Task.FromResult(Answer(status, JsonSerializer.Serialize(record, call.Provider.Wire), null, null)));
    }

    /// <summary>
    /// The next send is answered <paramref name="status"/> with <paramref name="json"/> as it's written: the vendor's answer as
    /// its documentation shows it, for an adapter whose records the test can't name, or one its records wouldn't read.
    /// </summary>
    public VendorWire AnswersJson(HttpStatusCode status, string json, TimeSpan? retryAfter = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Queue(status, json, retryAfter, headers);
    }

    /// <summary>
    /// The next send is answered <paramref name="status"/> with <paramref name="body"/> under <paramref name="contentType"/>:
    /// a document that's no record (a PDF, an image), which its action reads as bytes, as a stand-in's
    /// <see cref="StandInAnswer.Body"/> answers one. The array is the answer, read at each send: left unchanged while queued.
    /// </summary>
    public VendorWire AnswersBody(HttpStatusCode status, string contentType, byte[] body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(body);
        _ = MediaTypeHeaderValue.Parse(contentType);
        return Queue((_, _) =>
        {
            // Parsed per send: an answer taken EveryTime hands each response a header of its own.
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        });
    }

    /// <summary>
    /// The next send is answered <paramref name="status"/> with a stream of server-sent events (<c>text/event-stream</c>), as
    /// <paramref name="events"/> writes them: each record as the provider's wire writes it, in the order written, then the
    /// stream's end, its break or its silence.
    /// </summary>
    public VendorWire Streams(HttpStatusCode status, Action<VendorEvents> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var written = new VendorEvents();
        events(written);
        return Queue((call, _) => Task.FromResult(new HttpResponseMessage(status) { Content = written.Content(call.Provider.Wire, Provider) }));
    }

    /// <summary>The next send never reaches the vendor's answer: the connection fails, as a transport's does.</summary>
    public VendorWire Unreachable() => Queue((call, _) =>
        throw new HttpRequestException(HttpRequestError.ConnectionError, $"{Provider} was unreached (a test's wire), sending {call.Action.Name}."));

    /// <summary>
    /// The next send is never answered: it waits until the attempt's timeout (<c>Calls:AttemptTimeout</c>, set short in the
    /// test's configuration) or its caller gives up.
    /// </summary>
    public VendorWire TimesOut() => Queue(async (_, ct) =>
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        throw new System.Diagnostics.UnreachableException();
    });

    /// <summary>
    /// The answer queued last answers every send after it too, however many attempts the provider's retries make: a vendor
    /// down for the whole call (<c>Answers(HttpStatusCode.ServiceUnavailable).EveryTime()</c>) without the test counting them.
    /// It's the last answer the wire gives, so nothing is queued after it.
    /// </summary>
    public VendorWire EveryTime()
    {
        lock (_lock)
        {
            _every = _last ?? throw new InvalidOperationException(TestingChecks.WireEveryTimeOfNothing.Format(Provider));
        }
        return this;
    }

    /// <summary>
    /// Drops every answer still queued, an <see cref="EveryTime"/> included, and what the wire was sent: called first by a test
    /// of a Host its collection shares, so an answer an earlier test queued and never had taken (it failed before its send)
    /// answers none of this test's sends, and <see cref="Sent"/> is this test's.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _answers.Clear();
            _sent.Clear();
            _last = null;
            _every = null;
        }
    }

    private VendorWire Queue(HttpStatusCode status, string? json, TimeSpan? retryAfter, IReadOnlyDictionary<string, string>? headers)
    {
        if (retryAfter is { } wait && (wait < TimeSpan.Zero || wait.Ticks % TimeSpan.TicksPerSecond != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(retryAfter), wait, "A Retry-After is whole seconds, none or more.");
        }
        return Queue((_, _) => Task.FromResult(Answer(status, json, retryAfter, headers)));
    }

    private VendorWire Queue(Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        lock (_lock)
        {
            if (_every is not null)
            {
                throw new InvalidOperationException(TestingChecks.WireAfterEveryTime.Format(Provider));
            }
            _answers.Enqueue(answer);
            _last = answer;
        }
        return this;
    }

    /// <param name="json">The body, or null for none: a bodyless answer carries no content type the test didn't queue.</param>
    private static HttpResponseMessage Answer(HttpStatusCode status, string? json, TimeSpan? retryAfter, IReadOnlyDictionary<string, string>? headers)
    {
        var response = new HttpResponseMessage(status);
        if (json is not null)
        {
            response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        if (retryAfter is { } wait)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        }
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.Remove(name);
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }
        return response;
    }

    /// <summary>What vets a tenant's endpoint's destination, as production's connection does: the test's resolver, or none told.</summary>
    internal Func<EndpointGuard?>? Guard { get; set; }

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var call = ProviderCall.Of(request);
        if (call.Request.Endpoint is { } endpoint)
        {
            var host = request.RequestUri!.IdnHost;
            var guard = Guard?.Invoke() ?? throw new InvalidOperationException(TestingChecks.WireEndpointUnresolved.Format(Provider, host));
            try
            {
                await guard.VetAsync(host, call.Provider.Localhost, ct);
            }
            catch (DestinationRefusedException refused)
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, $"{endpoint.Origin} was refused as it connected (a test's wire).", refused);
            }
        }
        var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
        var sent = new VendorSend(call, request, System.Text.Encoding.UTF8.GetString(bytes), bytes);
        Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>>? answer;
        lock (_lock)
        {
            _sent.Add(sent);
            answer = _answers.TryDequeue(out var next) ? next : _every;
            if (_answers.Count == 0 && _every is null)
            {
                // Every answer queued has been given: EveryTime() now would revive one for sends nobody queued.
                _last = null;
            }
        }
        if (answer is null)
        {
            throw new InvalidOperationException(TestingChecks.WireUnanswered.Format(Provider, sent));
        }
        var response = await answer(call, ct);
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>
/// A streamed answer as a test writes it (<see cref="VendorWire.Streams"/>): its events in order, then how it stops. Each send
/// it answers reads it afresh, so one queued <c>EveryTime()</c> streams the same events to each.
/// </summary>
public sealed class VendorEvents
{
    private readonly List<Func<JsonSerializerOptions, string>> _events = [];
    private Ending _ending;

    internal VendorEvents()
    {
    }

    private enum Ending
    {
        Ends,
        BreaksOff,
        GoesIdle,
    }

    /// <summary>An event whose data is <paramref name="record"/>, one of the vendor's records as the provider's wire writes it, named <paramref name="name"/> where the vendor names its events.</summary>
    public VendorEvents Event<TRecord>(TRecord record, string? name = null)
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(record);
        VendorRecords.Hold(typeof(TRecord));
        _events.Add(wire => Framed(name, JsonSerializer.Serialize(record, wire)));
        return this;
    }

    /// <summary>An event whose data is <paramref name="data"/> as it's written: the vendor's JSON as its documentation shows it, or a sentinel (<c>[DONE]</c>).</summary>
    public VendorEvents EventData(string data, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        _events.Add(_ => Framed(name, data));
        return this;
    }

    /// <summary>After its events, the connection breaks off, as a transport's does mid-answer.</summary>
    public VendorEvents BreaksOff()
    {
        _ending = Ending.BreaksOff;
        return this;
    }

    /// <summary>After its events, nothing more: neither an end nor a byte, until the reader lets go of it (its idle timeout).</summary>
    public VendorEvents GoesIdle()
    {
        _ending = Ending.GoesIdle;
        return this;
    }

    // Each line of the data its own data field, as the spec frames one that spans lines.
    private static string Framed(string? name, string data) =>
        (name is null ? "" : $"event: {name}\n") + string.Concat(data.Split('\n').Select(line => $"data: {line.TrimEnd('\r')}\n")) + "\n";

    internal HttpContent Content(JsonSerializerOptions wire, string provider)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(_events.Select(e => e(wire))));
        var content = new Written(bytes, _ending, provider);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream") { CharSet = "utf-8" };
        return content;
    }

    /// <summary>The events written as they're asked for, then the stream's end, its break, or its silence until the read is let go of.</summary>
    private sealed class Written(byte[] bytes, Ending ending, string provider) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            switch (ending)
            {
                case Ending.BreaksOff:
                    throw new HttpRequestException(HttpRequestError.ResponseEnded, $"{provider}'s stream broke off (a test's wire).");
                case Ending.GoesIdle:
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    break;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

/// <summary>
/// One send the wire was handed, as it reached it. What arrived as its action sent it is read (its path, its query, its
/// headers, its body); a value a handler of the provider's added, changed or appended to (its authentication, a credential
/// chosen for the call) is only compared, so no assertion's message, and nothing this prints, holds a credential.
/// </summary>
public sealed class VendorSend
{
    private readonly ProviderSnapshot _request;
    private readonly JsonSerializerOptions _wire;
    private readonly KeyValuePair<string, string>[] _wireHeaders;
    private readonly Dictionary<string, string> _ownHeaders;
    private readonly Uri _sentTo;

    private readonly byte[] _bytes;

    internal VendorSend(ProviderCall call, HttpRequestMessage request, string body, byte[] bytes)
    {
        _bytes = bytes;
        _request = call.Request;
        _wire = call.Provider.Wire;
        // A tenant's endpoint is shown by its origin alone: its path and query are a credential.
        _sentTo = call.Request.Endpoint is null ? request.RequestUri! : call.Request.Shown;
        _wireHeaders = Headers(request);
        using var prepared = _request.Message();
        // Authorization is a credential whoever set it (a per-call credential, a client-credentials token, a token endpoint's
        // Basic client): compared, never read.
        _ownHeaders = Headers(prepared)
            .Where(h => !string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
            .Where(h => _request.Credential?.InHeader(h.Key) != true)
            .ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
        Action = call.Action.Name;
        Operation = call.Operation;
        Attempt = call.Attempts;
        Method = request.Method;
        var exchange = call.Provider.Client == typeof(ClientCredentialsEndpoint);
        Body = exchange ? WithoutSecret(body) : body;
        Bytes = exchange ? System.Text.Encoding.UTF8.GetBytes(Body) : bytes;
        var under = _request.Base.AbsolutePath;
        // A path credential's segment is shown as the action's path names it: the request reached here held to it whole.
        var path = _request.Endpoint is not null ? $"/{OpenedEndpoint.Placeholder}"
            : _request.Credential is { Place: CredentialPlace.Path }
            ? _request.Shown.AbsolutePath.Replace(Uri.EscapeDataString(ProviderCredential.InPath), ProviderCredential.InPath, StringComparison.Ordinal)
            : _sentTo.AbsolutePath;
        Path = path.StartsWith(under, StringComparison.Ordinal) ? path[under.Length..] : path;
    }

    /// <summary>A token exchange's form with its client secret's value written <c>[secret]</c>, so no assertion's message holds it.</summary>
    private static string WithoutSecret(string form) => string.Join('&', form.Split('&').Select(field =>
        field.IndexOf('=', StringComparison.Ordinal) is var at and >= 0
        && Uri.UnescapeDataString(field[..at].Replace('+', ' ')) == "client_secret" ? $"{field[..at]}=[secret]" : field));

    /// <summary>The action sent, as its <c>[ProviderAction("name")]</c> names it.</summary>
    public string Action { get; }

    /// <summary>The operation whose handler sent it (<see cref="AdapterOperation.Name"/> inside <see cref="AdapterOperation.Enter"/>), or <c>(none)</c>.</summary>
    public string Operation { get; }

    /// <summary>The call's attempt it was, from 1: a retry is the same call's next.</summary>
    public int Attempt { get; }

    /// <summary>The HTTP method it was sent with: <c>HttpMethod.Delete</c> for a <c>ProviderRequest.Delete</c>.</summary>
    public HttpMethod Method { get; }

    /// <summary>
    /// The path under the provider's base address, as it arrived (escaped): <c>prices/941</c>; a credential sent in the path
    /// (<c>ProviderCredential.Path</c>) as its placeholder, <c>{credential}/info.json/941</c>, compared with
    /// <see cref="Carries(ProviderCredential)"/>.
    /// </summary>
    public string Path { get; }

    /// <summary>The body as it was sent, or empty for none; a client-credentials exchange's with its client secret left out.</summary>
    public string Body { get; }

    /// <summary>
    /// The body's bytes exactly as they were sent, what a signature covers: a signed send verified by hand, as its receiver
    /// does. A client-credentials exchange's are its form with the client secret left out, as <see cref="Body"/> is.
    /// </summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <summary>
    /// A multipart body's parts as they arrived, in order (<c>ProviderContent.Related</c>, <c>FormData</c>), each its
    /// <c>Content-Type</c>, a form's name, and its bytes; empty for any other body.
    /// </summary>
    public IReadOnlyList<SentPart> Parts => SentPart.Of(Sent("Content-Type"), _bytes, _wire);

    /// <summary>
    /// The idempotency key the vendor read where its action sends it (a header, the query, a body's member): made of
    /// <see cref="SendId"/> and the operation's scope; null for an action that isn't keyed.
    /// </summary>
    public string? Key => _request.Key?.Value;

    /// <summary>The key the action was handed, <c>WithIdempotencyKey(...)</c> (its send id), or null for an action that isn't keyed.</summary>
    public string? SendId => _request.Handed;

    /// <summary>The connection of the credential chosen for the call (<c>WithCredential</c>), or null for the provider's own.</summary>
    public string? Connection => _request.Connection;

    /// <summary>
    /// A header as it arrived, when it's what its action set (<c>WithHeader</c>, its key, its send id, Levee's own
    /// <c>Accept</c> and <c>Content-Type</c>), or a signed send's <c>webhook-id</c>, <c>webhook-timestamp</c> and
    /// <c>webhook-signature</c> (<c>ProviderCredential.Signed</c>); null when it arrived without it. One a handler of the
    /// provider's added, changed or appended to is its authentication's, compared with <see cref="Carries(string, string)"/>
    /// and never read.
    /// </summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sent = Sent(name);
        // A signature's headers are what its receiver reads to verify it: none of them is the secret.
        if (sent is not null && !(_ownHeaders.TryGetValue(name, out var own) && own == sent)
            && !(_request.Credential is { Place: CredentialPlace.Signed } && Signing.Reserved(name)))
        {
            throw new InvalidOperationException(TestingChecks.WireCredentialRead.Format(name, Action, $"\"{name}\", expected"));
        }
        return sent;
    }

    /// <summary>
    /// A query value as it arrived, unescaped, when it's what its action put there (<c>WithQuery</c>); null when it arrived
    /// without it. One a handler added or changed, or a credential's, is compared, never read.
    /// </summary>
    public string? Query(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sent = Queried(_sentTo, name);
        var credential = _request.Credential is { Place: CredentialPlace.Query } inQuery && inQuery.Single.Name == name;
        if (sent is not null && (credential || Queried(_request.Target, name) != sent))
        {
            throw new InvalidOperationException(TestingChecks.WireCredentialRead.Format(name, Action, credential ? "credential" : $"\"{name}\", expected"));
        }
        return sent;
    }

    /// <summary>Whether it was sent with <paramref name="header"/> of exactly <paramref name="value"/>: an authentication's header compared, never printed.</summary>
    public bool Carries(string header, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(header);
        ArgumentNullException.ThrowIfNull(value);
        return string.Equals(Sent(header), value, StringComparison.Ordinal);
    }

    /// <summary>Whether it was sent with <paramref name="credential"/>, where the vendor reads it: every header of one in several.</summary>
    public bool Carries(ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return credential.Place switch
        {
            CredentialPlace.Query => string.Equals(Queried(_sentTo, credential.Single.Name), credential.Single.Value, StringComparison.Ordinal),
            CredentialPlace.Path => _request.Credential is { Place: CredentialPlace.Path }
                && string.Equals(_sentTo.AbsoluteUri, _request.PathedWith(credential.Single.Value), StringComparison.Ordinal),
            _ => credential.Parts.All(p => Carries(p.Name, p.Value)),
        };
    }

    /// <summary>
    /// Whether it was signed as Standard Webhooks sign one under <paramref name="secret"/> (<c>whsec_</c> and base64): one of
    /// its <c>webhook-signature</c>'s signatures is that secret's over its <c>webhook-id</c>, <c>webhook-timestamp</c> and the
    /// body as it was sent. Compared, never printed.
    /// </summary>
    public bool SignedWith(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        if (InboundRoot.Bytes(secret, InboundKeyText.StandardWebhooks) is not { Length: > 0 } key
            || Sent("webhook-id") is not { } id || Sent("webhook-timestamp") is not { } timestamp || Sent("webhook-signature") is not { } signatures)
        {
            return false;
        }
        var expected = Convert.ToBase64String(InboundSignatures.HmacSha256(key, System.Text.Encoding.UTF8.GetBytes($"{id}.{timestamp}."), _bytes));
        return signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(s => s.StartsWith("v1,", StringComparison.Ordinal) && InboundSignatures.Equal(expected, s[3..]));
    }

    /// <summary>The body read back as one of the vendor's records, as strictly as the provider's wire reads an answer.</summary>
    public T Read<T>()
        where T : class
    {
        VendorRecords.Hold(typeof(T));
        return JsonSerializer.Deserialize<T>(Body, _wire)
            ?? throw new InvalidOperationException($"{Action}'s body is null, not a {typeof(T).Name}.");
    }

    /// <summary>What it was, never what it carried: its action, method and path, and which attempt.</summary>
    public override string ToString() => $"{Action} ({Method} {Path}, attempt {Attempt})";

    private static KeyValuePair<string, string>[] Headers(HttpRequestMessage request) =>
        [.. request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .Select(h => new KeyValuePair<string, string>(h.Key, string.Join(", ", h.Value)))];

    private string? Sent(string name) =>
        _wireHeaders.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

    private static string? Queried(Uri address, string name) =>
        address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => Uri.UnescapeDataString(pair[0]) == name)
            .Select(pair => pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "")
            .FirstOrDefault();
}

public static class VendorWireServiceCollectionExtensions
{
    /// <summary>
    /// Fakes <paramref name="provider"/>'s wire, by its typed client's <c>[Provider("name")]</c>, and returns it to queue
    /// answers on and assert what it was sent: its primary handler alone, so every other client (another vendor's, a
    /// token endpoint's) keeps its own, and everything above it is what production runs.
    /// </summary>
    public static VendorWire AddLeveeVendorWire(this IServiceCollection services, string provider)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        if (services.Any(d => d.ImplementationInstance is VendorWire { } faked && faked.Provider == provider))
        {
            throw new InvalidOperationException(TestingChecks.WireTwice.Format(provider));
        }
        var wire = new VendorWire(provider);
        services.AddSingleton(wire);
        // A faked wire is the test's whole answer: nothing of Development's (a stand-in, a capture, a dev token) meets its sends.
        services.AddSingleton(new FakedWire(provider));
        // A test of an adapter alone has no database keeping the installation's secret.
        services.TryAddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        services.TryAddSingleton<IKeptTokens, KeptTokensInMemory>();
        services.TryAddSingleton<IKeptStore>(s => new KeptStoreInMemory(s.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton(new InboundPollsHeld(() => !wire.Background));
        // A holder's adapter would take answers another test queued, as a poll would.
        services.AddSingleton(new InboundSocketsHeld(() => false));
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(s => new WireAttached(wire, s));
        services.AddSingleton<IHttpMessageHandlerBuilderFilter>(s =>
        {
            wire.Guard = () => s.GetService<IEndpointResolver>() is EndpointResolver ? s.GetService<EndpointGuard>() : null;
            return new WireAsPrimary(wire, s.GetServices<ProviderRegistration>());
        });
        // A token endpoint a user's grants are exchanged at is built apart from the factory: its fake is taken by its name.
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey(provider), (_, _) => WireAsPrimary.Fake(wire));
        return wire;
    }
}

/// <summary>How a poll a test drove ended.</summary>
public enum InboundPollEnd
{
    /// <summary>Its page kept and its cursor advanced; what it kept is processed on the Host's worker.</summary>
    Kept,

    /// <summary>No root, or one the source's <c>where</c> leaves out: nothing to poll.</summary>
    Gone,

    /// <summary>
    /// Another poll holds the connection, it's backing off after a refusal, or, for a child polled by its age, its age's step since
    /// its last kept poll hasn't passed, on the database's clock.
    /// </summary>
    Held,

    /// <summary>Its lease ran out while it read: nothing kept.</summary>
    Lapsed,

    /// <summary>A failure that may pass: nothing kept, polled again from the same cursor.</summary>
    Failed,

    /// <summary>Refused, or the poll threw: backed off.</summary>
    Refused,

    /// <summary>Its lease, cursor or root changed while it read: nothing kept.</summary>
    Lost,
}

/// <summary>The wire told the Host it's faked in as the Host starts, so a test's poll runs there.</summary>
internal sealed class WireAttached(VendorWire wire, IServiceProvider host) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        wire.Attach(host);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// The wire set as the primary handler of its provider's client alone, after every configuration of it has had its say (a
/// <c>ConfigurePrimaryHttpMessageHandler</c> registered before or after it), so no transport of the app's sends what the
/// test faked, and Levee's pipeline goes around it as it goes around .NET's own. A provider no typed client names, or two
/// name, is refused as the client factory is made, before anything is sent.
/// </summary>
internal sealed class WireAsPrimary : IHttpMessageHandlerBuilderFilter
{
    private readonly VendorWire _wire;
    private readonly string _client;

    public WireAsPrimary(VendorWire wire, IEnumerable<ProviderRegistration> providers)
    {
        var registered = providers.ToList();
        _wire = wire;
        _client = registered.Where(p => p.Name == wire.Provider).ToList() switch
        {
            [var one] => one.ClientName,
            [] => throw new InvalidOperationException(TestingChecks.WireUnregistered.Format(wire.Provider,
                registered.Count == 0 ? "none is registered" : $"those registered are {string.Join(", ", registered.Select(p => $"'{p.Name}'"))}")),
            var several => throw new InvalidOperationException(TestingChecks.WireAmbiguous.Format(wire.Provider,
                string.Join(" and ", several.Select(p => p.Client.FullName)))),
        };
    }

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        if (builder.Name == _client)
        {
            builder.PrimaryHandler = new Handler(_wire);
        }
    };

    public static HttpMessageHandler Fake(VendorWire wire) => new Handler(wire);

    private sealed class Handler(VendorWire wire) : HttpMessageHandler, IFakedEndpointWire
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => wire.SendAsync(request, cancellationToken);
    }
}
