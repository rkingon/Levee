using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// What an action sends: a method, a path under its provider's base address, a query, headers, a body that's one of the
/// vendor's records, written by the provider's wire as JSON or as a form, or a document's bytes or parts
/// (<see cref="ProviderContent"/>), for a keyed action the vendor's idempotency key, and the connection it's authenticated
/// with, where the app has more than one.
/// </summary>
public sealed class ProviderRequest
{
    private readonly HttpMethod _method;
    private readonly string _path;
    private readonly object? _body;
    private readonly Type? _bodyType;
    private readonly bool _form;
    private bool _written;
    private KeyValuePair<string, string>[] _query = [];
    private KeyValuePair<string, string>[] _headers = [];
    private string? _key;
    private ProviderCredential? _credential;
    private ProviderCredentialExchange? _exchange;
    private string? _connection;
    private TenantEndpoint? _endpoint;
    private OpenedEndpoint? _opened;
    private OnceRun? _once;
    private TakenMessage? _taken;
    private long? _streamed;
    private WireSeen? _seen;
    private Func<CancellationToken, Task<OAuthHanded>>? _holding;
    private long? _started;
    private SdkCall? _sdk;
    private bool _fresh;
    private bool _watches;
    private KeptCall? _kept;

    private ProviderRequest(HttpMethod method, string path, object? body = null, Type? bodyType = null, bool form = false)
    {
        _method = method;
        _path = path;
        _body = body;
        _bodyType = bodyType;
        _form = form;
    }

    private ProviderRequest(HttpMethod method, TenantEndpoint endpoint, object? body = null, Type? bodyType = null)
        : this(method, ".", body, bodyType)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _endpoint = endpoint;
    }

    /// <summary>This request with what's named changed: a request is never changed in place, so one kept and sent twice is the same.</summary>
    private ProviderRequest Copy(KeyValuePair<string, string>[]? query = null, KeyValuePair<string, string>[]? headers = null, string? key = null,
        ProviderCredential? credential = null, ProviderCredentialExchange? exchange = null) => new(_method, _path, _body, _bodyType, _form)
    {
        _query = query ?? _query,
        _headers = headers ?? _headers,
        _key = key ?? _key,
        _credential = credential ?? _credential,
        _exchange = exchange ?? _exchange,
        _written = _written,
        _connection = _connection,
        _endpoint = _endpoint,
        _opened = _opened,
        _once = _once,
        _taken = _taken,
        _streamed = _streamed,
        _seen = _seen,
        _holding = _holding,
        _started = _started,
        _sdk = _sdk,
        _fresh = _fresh,
        _kept = _kept,
        _watches = _watches,
    };

    /// <summary>
    /// Opens the stream of <paramref name="operation"/>, a subscription of another Levee platform's
    /// (<see cref="ProviderAttribute.Platform"/>), asked with <paramref name="input"/>: sent with <c>StreamAsync</c>, its answer
    /// read with <see cref="ProviderReply.Items{T}"/>. The input goes in the address, so nothing secret goes in it.
    /// </summary>
    public static ProviderRequest Watch<TInput>(string operation, TInput input)
        where TInput : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(input);
        VendorRecords.Hold(typeof(TInput));
        var request = Get($"{Uri.EscapeDataString(operation)}/events").WithQuery("input", JsonSerializer.Serialize(input, LeveeJson.Answers));
        request._watches = true;
        return request;
    }

    /// <summary>A GET of <paramref name="path"/>, relative to the base address the provider was registered with.</summary>
    public static ProviderRequest Get(string path) => new(HttpMethod.Get, Relative(path));

    /// <summary>A DELETE of <paramref name="path"/>, relative to the provider's base address.</summary>
    public static ProviderRequest Delete(string path) => new(HttpMethod.Delete, Relative(path));

    /// <summary>A POST with no body to <paramref name="path"/>, relative to the provider's base address.</summary>
    public static ProviderRequest Post(string path) => new(HttpMethod.Post, Relative(path));

    /// <summary>
    /// A post whose body is a form (<c>application/x-www-form-urlencoded</c>), as an OAuth token endpoint takes one: one of
    /// the vendor's records, each member a field named as the provider's wire names it and written as one value (a null one
    /// left out), never logged, as no body is.
    /// </summary>
    public static ProviderRequest PostForm<TForm>(string path, TForm form)
        where TForm : notnull
    {
        ArgumentNullException.ThrowIfNull(form);
        return new(HttpMethod.Post, Relative(path), form, typeof(TForm), form: true);
    }

    /// <summary>A form posted to a token endpoint at its path and query as the app wrote them, sent untouched (<see cref="TokenEndpointPath"/>).</summary>
    internal static ProviderRequest PostFormTo<TForm>(string written, TForm form)
        where TForm : notnull => new(HttpMethod.Post, written, form, typeof(TForm), form: true) { _written = true };

    public static ProviderRequest Post<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Post, path, body);

    public static ProviderRequest Put<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Put, path, body);

    public static ProviderRequest Patch<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Patch, path, body);

    /// <summary>
    /// A DELETE carrying <paramref name="body"/>, for a vendor whose API requires one: HTTP gives a DELETE's body no general
    /// meaning, and some intermediaries drop it.
    /// </summary>
    public static ProviderRequest Delete<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Delete, path, body);

    /// <summary>A POST of <paramref name="content"/>, a document's bytes or a multipart body, to <paramref name="path"/>.</summary>
    public static ProviderRequest Post(string path, ProviderContent content) => With(HttpMethod.Post, path, content);

    /// <summary>A PUT of <paramref name="content"/>, a document's bytes or a multipart body, to <paramref name="path"/>.</summary>
    public static ProviderRequest Put(string path, ProviderContent content) => With(HttpMethod.Put, path, content);

    /// <summary>A PATCH of <paramref name="content"/>, a document's bytes or a multipart body, to <paramref name="path"/>.</summary>
    public static ProviderRequest Patch(string path, ProviderContent content) => With(HttpMethod.Patch, path, content);

    /// <summary>A DELETE carrying <paramref name="content"/>, for a vendor whose API requires a body on one.</summary>
    public static ProviderRequest Delete(string path, ProviderContent content) => With(HttpMethod.Delete, path, content);

    /// <summary>
    /// A GET of a tenant's endpoint, the one on the connection the operation loaded: its URL whole, opened as it's sent, through
    /// a client registered with <c>AddLeveeEndpointProvider</c>.
    /// </summary>
    public static ProviderRequest Get(TenantEndpoint endpoint) => new(HttpMethod.Get, endpoint);

    /// <summary>A DELETE of a tenant's endpoint.</summary>
    public static ProviderRequest Delete(TenantEndpoint endpoint) => new(HttpMethod.Delete, endpoint);

    /// <summary>A POST with no body to a tenant's endpoint.</summary>
    public static ProviderRequest Post(TenantEndpoint endpoint) => new(HttpMethod.Post, endpoint);

    /// <summary>A POST of <paramref name="body"/>, one of the app's published records, to a tenant's endpoint.</summary>
    public static ProviderRequest Post<TBody>(TenantEndpoint endpoint, TBody body)
        where TBody : notnull => To(HttpMethod.Post, endpoint, body);

    /// <summary>A PUT of <paramref name="body"/> to a tenant's endpoint.</summary>
    public static ProviderRequest Put<TBody>(TenantEndpoint endpoint, TBody body)
        where TBody : notnull => To(HttpMethod.Put, endpoint, body);

    /// <summary>A PATCH of <paramref name="body"/> to a tenant's endpoint.</summary>
    public static ProviderRequest Patch<TBody>(TenantEndpoint endpoint, TBody body)
        where TBody : notnull => To(HttpMethod.Patch, endpoint, body);

    /// <summary>A DELETE carrying <paramref name="body"/> to a tenant's endpoint, for one that requires a body on it.</summary>
    public static ProviderRequest Delete<TBody>(TenantEndpoint endpoint, TBody body)
        where TBody : notnull => To(HttpMethod.Delete, endpoint, body);

    /// <summary>A POST of <paramref name="content"/>, a document's bytes or a multipart body, to a tenant's endpoint.</summary>
    public static ProviderRequest Post(TenantEndpoint endpoint, ProviderContent content) => To(HttpMethod.Post, endpoint, content);

    /// <summary>A PUT of <paramref name="content"/> to a tenant's endpoint.</summary>
    public static ProviderRequest Put(TenantEndpoint endpoint, ProviderContent content) => To(HttpMethod.Put, endpoint, content);

    /// <summary>A PATCH of <paramref name="content"/> to a tenant's endpoint.</summary>
    public static ProviderRequest Patch(TenantEndpoint endpoint, ProviderContent content) => To(HttpMethod.Patch, endpoint, content);

    /// <summary>A DELETE carrying <paramref name="content"/> to a tenant's endpoint, for one that requires a body on it.</summary>
    public static ProviderRequest Delete(TenantEndpoint endpoint, ProviderContent content) => To(HttpMethod.Delete, endpoint, content);

    private static ProviderRequest To(HttpMethod method, TenantEndpoint endpoint, ProviderContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new(method, endpoint, content);
    }

    private static ProviderRequest To<TBody>(HttpMethod method, TenantEndpoint endpoint, TBody body)
        where TBody : notnull
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(method, endpoint, body, typeof(TBody));
    }

    /// <summary>The tenant's endpoint it's sent to, or null for a path under its provider's address.</summary>
    internal TenantEndpoint? Endpoint => _endpoint;

    /// <summary>The request with its endpoint opened for one send.</summary>
    internal ProviderRequest Aimed(OpenedEndpoint opened)
    {
        var aimed = Copy();
        aimed._opened = opened;
        return aimed;
    }

    /// <summary>The endpoint it was aimed at, opened, or null.</summary>
    internal OpenedEndpoint? Opened => _opened;

    /// <summary>The request as one call of an <see cref="Acts.Once"/> action sends it, every send of the call under one marker.</summary>
    internal ProviderRequest Probed(OnceRun once)
    {
        var probed = Copy();
        probed._once = once;
        return probed;
    }

    /// <summary>The call of an <see cref="Acts.Once"/> action it's sent in, or null.</summary>
    internal OnceRun? OnceRun => _once;

    /// <summary>
    /// A request someone else built (a vendor's SDK, handed the provider's pipeline), as a request of the provider's: its
    /// method, its address, its headers as they're set, and its body read once, its bytes and content headers kept as they
    /// are. Sent through <c>ProviderClient</c>'s entry as the declared action it's made in, so it's
    /// held to everything a typed send is before anything leaves; its address to the provider's origin, its key read from
    /// where its action declares it.
    /// </summary>
    internal static async Task<ProviderRequest> TakenAsync(HttpRequestMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        var address = message.RequestUri is { IsAbsoluteUri: true } uri ? uri
            : throw new InvalidOperationException("A request handed to a provider's pipeline names its whole address: its client's base address and the path it's sent to.");
        ProviderBody? body = null;
        if (message.Content is { } content)
        {
            body = new ProviderBody(await content.ReadAsByteArrayAsync(ct), content.Headers.ContentType?.MediaType ?? "application/octet-stream")
            {
                Headers = [.. Each(content.Headers.NonValidated)],
            };
        }
        return new(message.Method, address.AbsoluteUri)
        {
            _headers = [.. Each(message.Headers.NonValidated)],
            _taken = new TakenMessage(address, body, message.Version, message.VersionPolicy),
        };
    }

    private static IEnumerable<KeyValuePair<string, string>> Each(System.Net.Http.Headers.HttpHeadersNonValidated headers) =>
        headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v)));

    /// <summary>
    /// The request with its answer streamed: its first bytes read within the attempt, the rest as they arrive, up to
    /// <paramref name="cap"/> bytes (<see cref="AnswerRead.Stream"/>), its 2xx's body taken by the action's read as
    /// <see cref="ProviderReply.Open"/>.
    /// </summary>
    internal ProviderRequest Streamed(long cap)
    {
        var streamed = Copy();
        streamed._streamed = cap;
        return streamed;
    }

    /// <summary>The cap its answer is streamed to, or null for one read whole.</summary>
    internal long? StreamCap => _streamed;

    /// <summary>The request with what each of its sends did at the wire told to <paramref name="seen"/> as the send ends, however it ends.</summary>
    internal ProviderRequest Watched(WireSeen seen)
    {
        var watched = Copy();
        watched._seen = seen;
        return watched;
    }

    internal WireSeen? Seen => _seen;

    /// <summary>
    /// The request with the consent its credential is under asked of the store as each attempt is handed to the wire: a grant's
    /// token, or a refresh form under its claim, leaves only while that still stands.
    /// </summary>
    internal ProviderRequest Holding(Func<CancellationToken, Task<OAuthHanded>> holding)
    {
        var held = Copy();
        held._holding = holding;
        return held;
    }

    internal Func<CancellationToken, Task<OAuthHanded>>? Held => _holding;

    /// <summary>The request with its call begun at <paramref name="timestamp"/>, before it was sent: an SDK's, whose upload was read first.</summary>
    internal ProviderRequest Since(long timestamp)
    {
        var since = Copy();
        since._started = timestamp;
        return since;
    }

    /// <summary>When its call began, on the provider's clock, where that was before it was sent; null for a call begun as it's sent.</summary>
    internal long? Started => _started;

    /// <summary>The request an SDK made in <paramref name="call"/>, which it leaves within, and is cancelled by the end of.</summary>
    internal ProviderRequest Within(SdkCall call)
    {
        var within = Copy();
        within._sdk = call;
        return within;
    }

    /// <summary>The SDK call it was made in; null for a request of Levee's own making (a typed one, a token's exchange).</summary>
    internal SdkCall? Sdk => _sdk;

    /// <summary>Asks for a Levee platform's subscription (<see cref="Watch{TInput}"/>).</summary>
    internal bool Watches => _watches;

    /// <summary>The record the action handed as its body, before it's written; null for none, for a document's bytes or parts, and for a taken request.</summary>
    internal object? TypedBody => _taken is null && _body is not ProviderContent ? _body : null;

    /// <summary>Whether a document's body, as it's sent (its parts and framing included), is within <paramref name="max"/>; any other body is.</summary>
    internal bool ContentWithin(JsonSerializerOptions wire, long max) => _body is not ProviderContent content || content.Length(wire, max) is not null;

    /// <summary>The key it was handed, which an <see cref="Acts.Once"/> action's marker is kept under.</summary>
    internal string? Key => _key;

    /// <summary>The same request with <paramref name="name"/>=<paramref name="value"/> on its query, escaped.</summary>
    public ProviderRequest WithQuery(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return Copy(query: [.. _query, new(name, value)]);
    }

    /// <summary>The same request with a header of the vendor's (a version, a request's id), never logged.</summary>
    public ProviderRequest WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return Copy(headers: [.. _headers, new(name, value)]);
    }

    /// <summary>
    /// The same request asked of the vendor whatever's kept, where its action keeps its answer
    /// (<see cref="ProviderActionAttribute.Keeps"/>): this call skips the lookup, and an answer its read keeps replaces the one
    /// kept before, for every later call.
    /// </summary>
    public ProviderRequest Fresh()
    {
        var fresh = Copy();
        fresh._fresh = true;
        return fresh;
    }

    /// <summary>The same request, its answer kept as <paramref name="kept"/> decides: a kept action's send through its keeping read.</summary>
    internal ProviderRequest Keeping(KeptCall kept)
    {
        var keeping = Copy();
        keeping._kept = kept;
        return keeping;
    }

    /// <summary>How this call's answer is kept, where it's a kept action's sent through its keeping read; null otherwise.</summary>
    internal KeptCall? KeptCall => _kept;

    /// <summary>Whether this call skips a kept answer's lookup (<see cref="Fresh"/>).</summary>
    internal bool IsFresh => _fresh;

    /// <summary>Whether it's a request taken from what isn't one (an SDK's, <see cref="TakenAsync"/>).</summary>
    internal bool IsTaken => _taken is not null;

    /// <summary>
    /// What a kept answer's key holds of it: its method, its path as written (a credential in it still its placeholder), its
    /// query's pairs and the headers set by hand, each counted, and <paramref name="written"/>, its body written once.
    /// </summary>
    internal KeptRequest Kept(ProviderBody? written) => new([
        _method.Method, _path,
        "query", _query.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), .. _query.SelectMany(q => new[] { q.Key, q.Value }),
        "headers", _headers.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), .. _headers.SelectMany(h => new[] { h.Key.ToLowerInvariant(), h.Value }),
        "body", written is null ? "" : written.ContentType ?? written.MediaType, written is null ? "" : Convert.ToBase64String(written.Bytes),
    ]);

    /// <summary>The body's declared type, where it's one of the vendor's records; null for none or a document's content.</summary>
    internal Type? RecordType => _body is ProviderContent ? null : _bodyType;

    /// <summary>Whether its body is a document's content (<see cref="ProviderContent"/>).</summary>
    internal bool Content => _body is ProviderContent;

    /// <summary>
    /// The same request sent under <paramref name="key"/>, its send id: what makes every send of it one act at the vendor.
    /// For an <see cref="Acts.ByKey"/> action the vendor is sent a key Levee makes of the send id and the operation's scope
    /// under the installation's secret (the send id itself under <see cref="ProviderOptions.UnscopedKeys"/>), where the action
    /// names: its header, or its query parameter, which this adds; or its body's member, where the body carries the send id
    /// and Levee writes the key in its place. For an <see cref="Acts.Once"/> action, its marker's, sent nowhere. Taken from
    /// what the operation was asked (an order's id, the operation's own key), never made where it's sent: one made afresh is
    /// a new act each run. Well-formed text. The request it's called on is unchanged: send what it returns.
    /// </summary>
    public ProviderRequest WithIdempotencyKey(string key)
    {
        VendorKey.Hold(key, nameof(key));
        return Copy(key: key);
    }

    /// <summary>
    /// The same request authenticated by <paramref name="credential"/>, chosen for this call (a tenant's own, the platform's):
    /// sent where the vendor reads it, held there to the last handler before the wire, never logged, and its connection
    /// named on a billed send's record, so the vendor's invoice for each credential is reconciled against the sends made
    /// with it. A request with none is authenticated the provider's own way, configured where it's registered.
    /// </summary>
    public ProviderRequest WithCredential(ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        Once(credential.Connection);
        return Copy(credential: credential);
    }

    /// <summary>
    /// The same request authenticated by what <paramref name="exchange"/> has, the app's own exchange for the call's
    /// credential (a token per connection, its connections in its own database): had before the send, and when the action's
    /// read answers <see cref="ProviderReply.CredentialRefused"/>, had again and the request sent once more, the second
    /// recorded as a retry of the first. Each credential it has is held as <see cref="WithCredential(ProviderCredential)"/>
    /// holds one.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "No optional parameter: a credential and an exchange are told apart by their type.")]
    public ProviderRequest WithCredential(ProviderCredentialExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        Once("an exchange");
        return Copy(exchange: exchange);
    }

    private void Once(string another)
    {
        if (_credential is not null || _exchange is not null)
        {
            throw new InvalidOperationException(ProviderChecks.CredentialTwice.Format(another, _credential?.Connection ?? "an exchange"));
        }
    }

    /// <summary>The credential the action chose, as made: one an entity keeps sealed is opened as it's sent.</summary>
    internal ProviderCredential? Credential => _credential;

    /// <summary>The app's exchange for the call's credential, where it's had per send.</summary>
    internal ProviderCredentialExchange? Exchange => _exchange;

    /// <summary>
    /// The request authenticated by a token its connection's own client had, carrying the connection apart, which its record
    /// and span name, and no credential of its own.
    /// </summary>
    internal ProviderRequest Connected(string connection) => new(_method, _path, _body, _bodyType, _form)
    {
        _written = _written, _query = _query, _headers = _headers, _key = _key, _connection = connection, _endpoint = _endpoint, _opened = _opened, _once = _once,
        _taken = _taken, _streamed = _streamed, _seen = _seen, _holding = _holding, _started = _started, _sdk = _sdk, _fresh = _fresh, _kept = _kept,
    };

    /// <summary>The request with the credential its exchange had for one send.</summary>
    internal ProviderRequest Had(ProviderCredential credential) => new(_method, _path, _body, _bodyType, _form)
    {
        _written = _written, _query = _query, _headers = _headers, _key = _key, _credential = credential, _endpoint = _endpoint, _opened = _opened, _once = _once,
        _taken = _taken, _streamed = _streamed, _seen = _seen, _holding = _holding, _started = _started, _sdk = _sdk, _fresh = _fresh, _kept = _kept,
    };

    /// <summary>
    /// Whether it carries a credential of the action's own: one <see cref="WithCredential(ProviderCredential)"/> made, an
    /// exchange, or an Authorization header set by hand.
    /// </summary>
    internal bool Authenticated => _credential is not null || _exchange is not null
        || _headers.Any(h => string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase));

    /// <summary>A header the action set by hand that authenticates, which to a tenant's endpoint would be no credential held to it.</summary>
    internal string? Authenticating => _headers.Select(h => h.Key)
        .FirstOrDefault(h => h.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || h.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
            || h.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase));

    private static ProviderRequest With(HttpMethod method, string path, ProviderContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new(method, Relative(path), content);
    }

    private static ProviderRequest With<TBody>(HttpMethod method, string path, TBody body)
        where TBody : notnull
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(method, Relative(path), body, typeof(TBody));
    }

    private static string Relative(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Uri.TryCreate(path, UriKind.Relative, out _)
            ? path
            : throw new ArgumentException($"'{path}' isn't a path under the provider's base address: an action names a relative path, and its provider's registration the address.", nameof(path));
    }

    /// <summary>
    /// The request as <paramref name="action"/> sends it, taken once, before anything is: held to its provider's origin on
    /// the address as resolved, not the path as written (a path becomes another host in ways no reading of the text
    /// foresees, <c>" //host"</c> trimmed and resolved, and the provider's credentials go wherever the request does); its
    /// body one of the vendor's records, written once, so every attempt sends the same bytes; its key where the action
    /// repeats by one; and its credential, apart, so the last handler before the wire holds it as it was taken.
    /// </summary>
    /// <param name="sendId">A billed send's id, sent in its action's <c>SendIdHeader</c> where it names one.</param>
    /// <param name="token">The client-credentials token Levee had for it, where its provider authenticates by one: sent as its one Authorization.</param>
    /// <param name="written">Its body as written once already (<see cref="Written"/>), so a send made again after a 401 sends the same bytes.</param>
    /// <param name="vendorKey">The key the vendor is sent in place of the one it was handed (<see cref="VendorKey"/>), or null to send that one.</param>
    internal ProviderSnapshot Snapshot(Uri baseAddress, JsonSerializerOptions wire, ProviderAction action, string provider, Guid? sendId = null, string? token = null,
        ProviderBody? written = null, string? vendorKey = null)
    {
        var snapshot = Snapshotted(baseAddress, wire, action, provider, sendId, token, written, vendorKey);
        snapshot.Streamed = _streamed is not null && _taken is null;
        snapshot.Typed = TypedBody;
        snapshot.TypedType = _bodyType;
        return snapshot;
    }

    private ProviderSnapshot Snapshotted(Uri baseAddress, JsonSerializerOptions wire, ProviderAction action, string provider, Guid? sendId, string? token,
        ProviderBody? written, string? vendorKey)
    {
        if (token is not null && Authenticated)
        {
            throw new InvalidOperationException(ClientCredentialsChecks.CredentialOfItsOwn.Format(provider, action.Name));
        }
        if (_credential is { Place: not CredentialPlace.Signed } held && held.Parts.FirstOrDefault(p => _headers.Any(h => string.Equals(h.Key, p.Name, StringComparison.OrdinalIgnoreCase))
            || (held.Place == CredentialPlace.Query && _query.Any(q => q.Key == p.Name))) is { Name: { } byHand })
        {
            throw new InvalidOperationException(ProviderChecks.CredentialSetByHand.Format(provider, action.Name, byHand));
        }
        if (_taken is { } taken)
        {
            return Taken(taken, baseAddress, action, provider, sendId, token, vendorKey);
        }
        var handed = Keyed(action, provider);
        var key = handed is not null && vendorKey is not null ? handed with { Value = vendorKey } : handed;
        if (_credential is { } credential && Clash(credential, action, key) is { } clash)
        {
            throw new InvalidOperationException(ProviderChecks.CredentialInActionsPlace.Format(provider, action.Name, credential.Connection, clash.Where, clash.What));
        }
        var headers = Signed(action, provider, key);
        KeyValuePair<string, string>? sent = null;
        if (action.SendIdHeader is { } named)
        {
            if (_headers.Any(h => string.Equals(h.Key, named, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(ProviderChecks.SendIdHeaderSetByHand.Format(provider, action.Name, named));
            }
            if (sendId is { } id)
            {
                sent = new(named, id.ToString());
            }
        }
        if (_opened is { } aimed)
        {
            var added = _query.Length > 0 ? "WithQuery"
                : key is { At.Place: KeyPlace.Query } ? $"its key in the query's {key.At.Name}"
                : _credential is { Place: CredentialPlace.Query or CredentialPlace.Path } ? "a credential in its query or path"
                : null;
            if (added is not null)
            {
                throw new InvalidOperationException(EndpointChecks.EndpointQueried.Format(provider, action.Name, added));
            }
            var aimedBody = InBody(written ?? Written(wire), handed, key, action, provider);
            return new(_method, aimed.Target, baseAddress, headers, key, aimedBody, sent, _credential, null, aimed.Shown, _connection ?? aimed.Slot.Connection, aimed, handed: _key);
        }
        var queried = new List<KeyValuePair<string, string>>(_query);
        if (key is { At.Place: KeyPlace.Query } inQueryKey)
        {
            queried.Add(new(inQueryKey.At.Name, inQueryKey.Value));
        }
        if (_credential is { Place: CredentialPlace.Query } inQuery)
        {
            queried.Add(new(inQuery.Single.Name, inQuery.Single.Value));
        }
        var query = string.Join('&', queried.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        string Addressed(string path) => query.Length == 0 ? path : $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{query}";
        var target = _written ? TokenEndpointPath.At(baseAddress, Addressed(Pathed(action, provider))) : new Uri(baseAddress, Addressed(Pathed(action, provider)));
        if (!ProviderSnapshot.OnOrigin(target, baseAddress))
        {
            throw new InvalidOperationException(
                $"An action's path leads away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: escape what's put into a path (Uri.EscapeDataString).");
        }
        var body = InBody(written ?? Written(wire), handed, key, action, provider);
        KeyValuePair<string, string>? bearer = token is null ? null : new("Authorization", $"Bearer {token}");
        Uri? shown = null;
        if (_credential is { Place: CredentialPlace.Path } inPath)
        {
            // Resolved, a path can lose its segment (one of dots after it climbs over it): held to the address it sends.
            shown = new Uri(baseAddress, Addressed(_path));
            var placeholder = Uri.EscapeDataString(ProviderCredential.InPath);
            if (shown.AbsoluteUri.Split(placeholder).Length != 2
                || !string.Equals(shown.AbsoluteUri.Replace(placeholder, Uri.EscapeDataString(inPath.Single.Value), StringComparison.Ordinal), target.AbsoluteUri, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(ProviderChecks.CredentialPathUnplaced.Format(provider, action.Name, inPath.Connection));
            }
        }
        return new(_method, target, baseAddress, headers, key, body, sent, _credential, bearer, shown, _connection, handed: _key);
    }

    /// <summary>
    /// The body a key in its member is sent in: held to carry the key the action was handed, once, then carrying the vendor's
    /// key there instead, every other byte as written; <paramref name="written"/> itself untouched, so a send made again after
    /// a 401 starts from the same bytes.
    /// </summary>
    private static ProviderBody? InBody(ProviderBody? written, HeldKey? handed, HeldKey? sent, ProviderAction action, string provider)
    {
        if (handed is not { At.Place: KeyPlace.Member } member)
        {
            return written;
        }
        if (written?.ContentType is not null)
        {
            throw new InvalidOperationException(ProviderChecks.KeyMemberInDocument.Format(provider, action.Name, member.At.Name));
        }
        if (Unheld(written, member) is { } unheld)
        {
            throw new InvalidOperationException(ProviderChecks.KeyMemberUnheld.Format(provider, action.Name, member.At.Name, unheld));
        }
        return sent!.Value == member.Value ? written : Rekeyed(written!, member.At.Name, sent.Value);
    }

    /// <summary>The body with its one occurrence of <paramref name="member"/> carrying <paramref name="key"/>: a form's field, or a JSON object's text.</summary>
    private static ProviderBody Rekeyed(ProviderBody body, string member, string key)
    {
        if (body.MediaType == "application/x-www-form-urlencoded")
        {
            var fields = System.Text.Encoding.UTF8.GetString(body.Bytes).Split('&');
            for (var i = 0; i < fields.Length; i++)
            {
                if (ProviderSnapshot.Queried(fields[i], member).Length > 0)
                {
                    fields[i] = $"{fields[i].Split('=', 2)[0]}={Escaped(key)}";
                }
            }
            return body with { Bytes = System.Text.Encoding.UTF8.GetBytes(string.Join('&', fields)) };
        }
        var reader = new Utf8JsonReader(body.Bytes);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var named = reader.ValueTextEquals(member);
            reader.Read();
            if (named && reader.TokenType == JsonTokenType.String)
            {
                var (start, end) = ((int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                return body with { Bytes = [.. body.Bytes.AsSpan(0, start), .. JsonSerializer.SerializeToUtf8Bytes(key), .. body.Bytes.AsSpan(end)] };
            }
            reader.Skip();
        }
        throw new System.Diagnostics.UnreachableException($"A body held to carry its key in {member} carries none there.");
    }

    /// <summary>
    /// A taken request as <paramref name="action"/> sends it: held to the provider's origin before any handler sees it, its
    /// key read from where the action declares it, a billed one's send id added, and nothing else of the typed path's
    /// added (no <c>Accept</c>, no credential: its handlers authenticate it).
    /// </summary>
    private ProviderSnapshot Taken(TakenMessage taken, Uri baseAddress, ProviderAction action, string provider, Guid? sendId, string? token, string? vendorKey)
    {
        if (!ProviderSnapshot.OnOrigin(taken.Address, baseAddress))
        {
            throw new InvalidOperationException(
                $"{provider} {action.Name} was handed a request for {taken.Address.GetLeftPart(UriPartial.Authority)}, away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: a provider's pipeline sends only to its own vendor.");
        }
        if (action.Acts == Acts.Once && _once is null)
        {
            throw new InvalidOperationException(ProviderChecks.OnceUnprobed.Format(provider, action.Name));
        }
        string?[] found = action.Key switch
        {
            { Place: KeyPlace.Header, Name: var header } => [.. _headers.Where(h => string.Equals(h.Key, header, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)],
            { Place: KeyPlace.Query, Name: var parameter } => [.. ProviderSnapshot.Queried(taken.Address, parameter)],
            { Place: KeyPlace.Member, Name: var member } => Member(taken.Body, member),
            _ => [],
        };
        // Held to the stable key the app hands it, as the vendor is sent it, never the one the maker happened to send: an SDK's
        // key made per invocation is a new act on every run.
        HeldKey? key = (action.Key, vendorKey ?? _key, found) switch
        {
            // Its marker's, never the vendor's.
            (null, null, _) when action.Acts == Acts.Once => throw new InvalidOperationException(ProviderChecks.KeyMissing.Format(provider, action.Name)),
            (null, _, _) when action.Acts == Acts.Once => null,
            (null, null, _) => null,
            (null, { }, _) => throw new InvalidOperationException(ProviderChecks.KeyUnexpected.Format(provider, action.Name, action.Acts)),
            ({ }, null, _) or ({ }, _, []) => throw new InvalidOperationException(ProviderChecks.KeyMissing.Format(provider, action.Name)),
            ({ } at, { } stable, [{ } only]) when string.Equals(only, stable, StringComparison.Ordinal) => new(at, only),
            ({ } at, _, _) => throw new InvalidOperationException(ProviderChecks.TakenKeyOther.Format(provider, action.Name, at.Where)),
        };
        var headers = key is { At.Place: KeyPlace.Header } carried
            ? [.. _headers.Where(h => !string.Equals(h.Key, carried.At.Name, StringComparison.OrdinalIgnoreCase))]
            : _headers;
        KeyValuePair<string, string>? sent = null;
        if (action.SendIdHeader is { } named)
        {
            if (_headers.Any(h => string.Equals(h.Key, named, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(ProviderChecks.SendIdHeaderSetByHand.Format(provider, action.Name, named));
            }
            if (sendId is { } id)
            {
                sent = new(named, id.ToString());
            }
        }
        KeyValuePair<string, string>? bearer = token is null ? null : new("Authorization", $"Bearer {token}");
        return new(_method, taken.Address, baseAddress, headers, key, taken.Body, sent, null, bearer, taken: taken, handed: _key);
    }

    /// <summary>
    /// Every occurrence of a body's top-level <paramref name="member"/>, a form's field or a JSON object's member, each its
    /// text, or null where it isn't text: a vendor that reads another occurrence than the one held reads another key.
    /// </summary>
    private static string?[] Member(ProviderBody? body, string member)
    {
        if (body is null)
        {
            return [];
        }
        if (body.MediaType == "application/x-www-form-urlencoded")
        {
            return [.. ProviderSnapshot.Queried(System.Text.Encoding.UTF8.GetString(body.Bytes), member)];
        }
        try
        {
            using var json = JsonDocument.Parse(body.Bytes);
            return json.RootElement.ValueKind != JsonValueKind.Object ? []
                : [.. json.RootElement.EnumerateObject().Where(m => m.Name == member).Select(m => m.Value.ValueKind == JsonValueKind.String ? m.Value.GetString() : null)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The action's headers, and a signed send's <c>webhook-id</c>: a keyed write's key, the same on every send of one act; a
    /// read's minted for the call. A write that isn't keyed isn't signed, and no header a signature takes is set by hand.
    /// </summary>
    private KeyValuePair<string, string>[] Signed(ProviderAction action, string provider, HeldKey? key)
    {
        if (_credential is not { Place: CredentialPlace.Signed })
        {
            return _headers;
        }
        if (_headers.FirstOrDefault(h => Signing.Reserved(h.Key)) is { Key: { } byHand })
        {
            throw new InvalidOperationException(ProviderChecks.SignedHeaderByHand.Format(provider, action.Name, byHand));
        }
        if (key is { At.Place: KeyPlace.Header, At.Name: var keyHeader } && Signing.Reserved(keyHeader) && !Signing.IsId(keyHeader))
        {
            throw new InvalidOperationException(ProviderChecks.ReservedForSigning.Format(provider, action.Name, "idempotency key", keyHeader));
        }
        if (action.SendIdHeader is { } sendId && Signing.Reserved(sendId))
        {
            throw new InvalidOperationException(ProviderChecks.ReservedForSigning.Format(provider, action.Name, "send id", sendId));
        }
        var id = action.Acts switch
        {
            Acts.ByKey => key!.Value,
            Acts.Once => _key!,
            Acts.Reads => $"msg_{Guid.CreateVersion7():N}",
            _ => throw new InvalidOperationException(ProviderChecks.SignedUnkeyedWrite.Format(provider, action.Name, action.Acts)),
        };
        return key is { At.Place: KeyPlace.Header } carried && Signing.IsId(carried.At.Name) ? _headers : [.. _headers, new(Signing.Id, id)];
    }

    /// <summary>
    /// Where a credential would go that the action sends something else of its own: its key's header or query parameter, or
    /// its send id's header. Sent in one place, the vendor would read one and the record name the other.
    /// </summary>
    private static (string Where, string What)? Clash(ProviderCredential credential, ProviderAction action, HeldKey? key) => credential.Place switch
    {
        CredentialPlace.Header when key is { At.Place: KeyPlace.Header } header && credential.InHeader(header.At.Name) => (header.At.Name, "idempotency key"),
        CredentialPlace.Header when action.SendIdHeader is { } sendId && credential.InHeader(sendId) => (sendId, "send id"),
        CredentialPlace.Query when key is { At.Place: KeyPlace.Query } query && credential.Single.Name == query.At.Name => (query.At.Where, "idempotency key"),
        _ => null,
    };

    /// <summary>
    /// What's wrong with a body that's to carry the action's key as its member: null where it carries it once, at its top
    /// level, as the wire names it, equal to the key; otherwise what it does instead, never the key or the body.
    /// </summary>
    private static string? Unheld(ProviderBody? body, HeldKey key)
    {
        if (body is null)
        {
            return "is empty";
        }
        string[] found;
        if (body.MediaType == "application/x-www-form-urlencoded")
        {
            found = ProviderSnapshot.Queried(System.Text.Encoding.UTF8.GetString(body.Bytes), key.At.Name);
        }
        else
        {
            using var json = JsonDocument.Parse(body.Bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return "isn't an object";
            }
            // A null is no key, as a form leaves a null member out.
            var members = json.RootElement.EnumerateObject().Where(m => m.Name == key.At.Name && m.Value.ValueKind != JsonValueKind.Null).Select(m => m.Value).ToList();
            if (members.Any(m => m.ValueKind != JsonValueKind.String))
            {
                return "carries it as something other than text";
            }
            found = [.. members.Select(m => m.GetString()!)];
        }
        return found switch
        {
            [] => "doesn't carry it",
            [var only] when string.Equals(only, key.Value, StringComparison.Ordinal) => null,
            [_] => "carries another value there than the key it was sent with",
            _ => "carries it more than once",
        };
    }

    /// <summary>
    /// The path with a path credential put where it names <c>{credential}</c>, once and before any query, escaped as a
    /// segment's data so it can't add a segment, a query or a fragment; a placeholder with no path credential to fill it,
    /// or a path credential with no placeholder, is refused.
    /// </summary>
    private string Pathed(ProviderAction action, string provider)
    {
        var end = _path.IndexOfAny(['?', '#']) is var at and >= 0 ? at : _path.Length;
        var first = _path.IndexOf(ProviderCredential.InPath, StringComparison.Ordinal);
        var once = first >= 0 && first < end && _path.IndexOf(ProviderCredential.InPath, first + 1, StringComparison.Ordinal) < 0;
        return (_credential, first >= 0) switch
        {
            ({ Place: CredentialPlace.Path } held, _) when once => _path.Replace(ProviderCredential.InPath, Uri.EscapeDataString(held.Single.Value), StringComparison.Ordinal),
            ({ Place: CredentialPlace.Path } held, _) => throw new InvalidOperationException(ProviderChecks.CredentialPathUnplaced.Format(provider, action.Name, held.Connection)),
            (_, false) => _path,
            _ => throw new InvalidOperationException(ProviderChecks.CredentialPlaceholderUnfilled.Format(provider, action.Name)),
        };
    }

    /// <summary>Its body, one of the vendor's records, as the provider's wire writes it: held to the rule for a body, then written once.</summary>
    internal ProviderBody? Written(JsonSerializerOptions wire)
    {
        if (_taken is { } taken)
        {
            return taken.Body;
        }
        if (_bodyType is not null)
        {
            VendorRecords.Hold(_bodyType);
            if (_form)
            {
                VendorRecords.HoldForm(_bodyType);
            }
        }
        return _body is null ? null
            : _body is ProviderContent content ? content.Written(wire)
            : _form ? Form(_body, _bodyType!, wire)
            : new ProviderBody(JsonSerializer.SerializeToUtf8Bytes(_body, _bodyType!, wire), "application/json");
    }

    /// <summary>
    /// A form's fields as the wire writes the record: each member by its wire name, its one value as the JSON's text, a null
    /// one left out, escaped as a form is (a space a <c>+</c>).
    /// </summary>
    private static ProviderBody Form(object form, Type type, JsonSerializerOptions wire)
    {
        using var written = JsonSerializer.SerializeToDocument(form, type, wire);
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var member in written.RootElement.EnumerateObject())
        {
            var value = member.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => member.Value.GetString(),
                JsonValueKind.Number => member.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                // HoldForm refused every member the wire writes as anything else, before this runs.
                _ => throw new System.Diagnostics.UnreachableException($"{type.Name}.{member.Name} is a form's field the wire wrote as {member.Value.ValueKind}."),
            };
            if (value is not null)
            {
                fields.Add(new(member.Name, value));
            }
        }
        var encoded = string.Join('&', fields.Select(f => $"{Escaped(f.Key)}={Escaped(f.Value)}"));
        return new(System.Text.Encoding.UTF8.GetBytes(encoded), "application/x-www-form-urlencoded");
    }

    private static string Escaped(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    private HeldKey? Keyed(ProviderAction action, string provider) => (action.Key, _key) switch
    {
        // Its marker's, never the vendor's.
        (null, null) when action.Acts == Acts.Once => throw new InvalidOperationException(ProviderChecks.KeyMissing.Format(provider, action.Name)),
        (null, _) when action.Acts == Acts.Once => null,
        ({ Place: KeyPlace.Header, Name: var header }, _) when _headers.Any(h => string.Equals(h.Key, header, StringComparison.OrdinalIgnoreCase)) =>
            throw new InvalidOperationException(ProviderChecks.KeyHeaderSetByHand.Format(provider, action.Name, header)),
        ({ Place: KeyPlace.Query, Name: var parameter }, _) when _query.Any(q => q.Key == parameter) || PathQueries(parameter) =>
            throw new InvalidOperationException(ProviderChecks.KeyQuerySetByHand.Format(provider, action.Name, parameter)),
        ({ } at, { } key) => new(at, key),
        (null, null) => null,
        ({ }, null) => throw new InvalidOperationException(ProviderChecks.KeyMissing.Format(provider, action.Name)),
        (null, { }) => throw new InvalidOperationException(ProviderChecks.KeyUnexpected.Format(provider, action.Name, action.Acts)),
    };

    /// <summary>Whether the query written into the action's path names <paramref name="parameter"/>.</summary>
    private bool PathQueries(string parameter)
    {
        var start = _path.IndexOf('?', StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }
        var end = _path.IndexOf('#', start) is var hash and >= 0 ? hash : _path.Length;
        return ProviderSnapshot.Queried(_path[(start + 1)..end], parameter).Length > 0;
    }
}

/// <summary>A request's body as it's sent on every attempt: its bytes, and what they are.</summary>
internal sealed record ProviderBody(byte[] Bytes, string MediaType)
{
    /// <summary>The content headers of a body taken as another built it, put back as they were; null for one an action wrote.</summary>
    public KeyValuePair<string, string>[]? Headers { get; init; }

    /// <summary>
    /// The <c>Content-Type</c> of a document's bytes or parts (<see cref="ProviderContent"/>), sent as it is: its own
    /// parameters, a multipart's boundary, no charset added. Null for a record's body, sent as UTF-8.
    /// </summary>
    public string? ContentType { get; init; }
}

/// <summary>A request someone else built, as it was taken: its address and its body.</summary>
internal sealed record TakenMessage(Uri Address, ProviderBody? Body, Version Version, HttpVersionPolicy VersionPolicy);

/// <summary>
/// What a send did at the wire, told as each of its calls ends, however it ends (an answer, a failure, the caller's
/// cancellation): whether any attempt was handed over, and what the vendor itself answered last. Two failures that answer
/// alike (an authentication handler's before the wire, a connection lost after it) are told apart here, which an exchange
/// that spends what it sends needs to know whether it was spent.
/// </summary>
internal sealed class WireSeen
{
    private int _reached;
    private int _status;

    public bool Reached => Volatile.Read(ref _reached) == 1;

    public int? Status => Volatile.Read(ref _status) is var status and > 0 ? status : null;

    internal void Saw(ProviderCall call)
    {
        if (call.EverReached)
        {
            Volatile.Write(ref _reached, 1);
        }
        if (call.WireStatus is { } status)
        {
            Volatile.Write(ref _status, status);
        }
    }
}
