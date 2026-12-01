using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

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

    internal VendorWire(string provider) => Provider = provider;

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
        AnswersJson(status, "", retryAfter, headers);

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
        if (retryAfter is { } wait && (wait < TimeSpan.Zero || wait.Ticks % TimeSpan.TicksPerSecond != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(retryAfter), wait, "A Retry-After is whole seconds, none or more.");
        }
        return Queue((_, _) => Task.FromResult(Answer(status, json, retryAfter, headers)));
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

    private static HttpResponseMessage Answer(HttpStatusCode status, string body, TimeSpan? retryAfter, IReadOnlyDictionary<string, string>? headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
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

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var call = ProviderCall.Of(request);
        var sent = new VendorSend(call, request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        Func<ProviderCall, CancellationToken, Task<HttpResponseMessage>>? answer;
        lock (_lock)
        {
            _sent.Add(sent);
            answer = _answers.TryDequeue(out var next) ? next : _every;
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
/// One send the wire was handed, as it reached it. What its action sent is read (its path, its query, its headers, its
/// body); what authenticated it (the provider's handlers' headers, a credential chosen for the call) is only compared, so
/// no assertion's message, and nothing this prints, holds a credential.
/// </summary>
public sealed class VendorSend
{
    private readonly ProviderSnapshot _request;
    private readonly JsonSerializerOptions _wire;
    private readonly KeyValuePair<string, string>[] _wireHeaders;
    private readonly Uri _sentTo;

    internal VendorSend(ProviderCall call, HttpRequestMessage request, string body)
    {
        _request = call.Request;
        _wire = call.Provider.Wire;
        _sentTo = request.RequestUri!;
        _wireHeaders = [.. request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .Select(h => new KeyValuePair<string, string>(h.Key, string.Join(", ", h.Value)))];
        Action = call.Action.Name;
        Operation = call.Operation;
        Attempt = call.Attempts;
        Method = request.Method;
        Body = body;
        var under = _request.Base.AbsolutePath;
        var path = _request.Target.AbsolutePath;
        Path = path.StartsWith(under, StringComparison.Ordinal) ? path[under.Length..] : path;
    }

    /// <summary>The action sent, as its <c>[ProviderAction("name")]</c> names it.</summary>
    public string Action { get; }

    /// <summary>The operation whose handler sent it (<see cref="AdapterOperation.Name"/> inside <see cref="AdapterOperation.Enter"/>), or <c>(none)</c>.</summary>
    public string Operation { get; }

    /// <summary>The call's attempt it was, from 1: a retry is the same call's next.</summary>
    public int Attempt { get; }

    public HttpMethod Method { get; }

    /// <summary>The path under the provider's base address, as it was sent (escaped): <c>prices/941</c>.</summary>
    public string Path { get; }

    /// <summary>The body as it was sent, or empty for none.</summary>
    public string Body { get; }

    /// <summary>The idempotency key it carried, in its action's key header, or null for an action that isn't keyed.</summary>
    public string? Key => _request.Key?.Value;

    /// <summary>The connection of the credential chosen for the call (<c>WithCredential</c>), or null for the provider's own.</summary>
    public string? Connection => _request.Connection;

    /// <summary>
    /// A header its action set (<c>WithHeader</c>, its key's, its send id's), or Levee's own (<c>Accept</c>,
    /// <c>Content-Type</c>); null when it was sent without it. One its action didn't set is its authentication's, compared
    /// with <see cref="Carries(string, string)"/> and never read.
    /// </summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sent = Sent(name);
        if (sent is not null && !Own(name))
        {
            throw new InvalidOperationException(TestingChecks.WireCredentialRead.Format(name, Action, $"\"{name}\", expected"));
        }
        return sent;
    }

    /// <summary>A value its action put in the query (<c>WithQuery</c>), unescaped; null when it put none of the name. A credential's is compared, never read.</summary>
    public string? Query(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_request.Credential is { Place: CredentialPlace.Query } credential && credential.Name == name)
        {
            throw new InvalidOperationException(TestingChecks.WireCredentialRead.Format(name, Action, "credential"));
        }
        return Queried(_request.Target, name);
    }

    /// <summary>Whether it was sent with <paramref name="header"/> of exactly <paramref name="value"/>: an authentication's header compared, never printed.</summary>
    public bool Carries(string header, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(header);
        ArgumentNullException.ThrowIfNull(value);
        return string.Equals(Sent(header), value, StringComparison.Ordinal);
    }

    /// <summary>Whether it was sent with <paramref name="credential"/>, where the vendor reads it.</summary>
    public bool Carries(ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return credential.Place == CredentialPlace.Query
            ? string.Equals(Queried(_sentTo, credential.Name), credential.Value, StringComparison.Ordinal)
            : Carries(credential.Name, credential.Value);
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

    private bool Own(string name) =>
        name.Equals("Accept", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
        || _request.Headers.Any(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
        || (_request.Key is { } key && string.Equals(key.Key, name, StringComparison.OrdinalIgnoreCase))
        || (_request.SendId is { } id && string.Equals(id.Key, name, StringComparison.OrdinalIgnoreCase));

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
        services.AddSingleton<IConfigureOptions<HttpClientFactoryOptions>>(s => new WireAsPrimary(wire, s.GetServices<ProviderRegistration>()));
        return wire;
    }
}

/// <summary>
/// The wire set as the primary handler of its provider's client alone, as the factory builds it, so Levee's pipeline goes
/// around it as it goes around .NET's own. A provider no typed client names is refused as the first client is made, before
/// anything is sent to the vendor itself.
/// </summary>
internal sealed class WireAsPrimary : IConfigureNamedOptions<HttpClientFactoryOptions>
{
    private readonly VendorWire _wire;
    private readonly string _client;

    public WireAsPrimary(VendorWire wire, IEnumerable<ProviderRegistration> providers)
    {
        var registered = providers.ToList();
        _wire = wire;
        _client = registered.FirstOrDefault(p => p.Name == wire.Provider)?.ClientName
            ?? throw new InvalidOperationException(TestingChecks.WireUnregistered.Format(wire.Provider,
                registered.Count == 0 ? "none is registered" : $"those registered are {string.Join(", ", registered.Select(p => $"'{p.Name}'"))}"));
    }

    public void Configure(string? name, HttpClientFactoryOptions options)
    {
        if (name == _client)
        {
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = new Handler(_wire));
        }
    }

    public void Configure(HttpClientFactoryOptions options) => Configure(Options.DefaultName, options);

    private sealed class Handler(VendorWire wire) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => wire.SendAsync(request, cancellationToken);
    }
}
