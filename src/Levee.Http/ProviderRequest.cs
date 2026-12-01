using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// What an action sends: a method, a path under its provider's base address, a query, headers, a body that's one of the
/// vendor's records, written by the provider's wire as JSON or as a form, for a keyed action the vendor's idempotency key,
/// and the connection it's authenticated with, where the app has more than one.
/// </summary>
public sealed class ProviderRequest
{
    private readonly HttpMethod _method;
    private readonly string _path;
    private readonly object? _body;
    private readonly Type? _bodyType;
    private readonly bool _form;
    private readonly KeyValuePair<string, string>[] _query;
    private readonly KeyValuePair<string, string>[] _headers;
    private readonly string? _key;
    private readonly string? _connection;
    private readonly ProviderCredential? _credential;

    private ProviderRequest(HttpMethod method, string path, object? body, Type? bodyType, bool form, KeyValuePair<string, string>[] query,
        KeyValuePair<string, string>[] headers, string? key, string? connection, ProviderCredential? credential = null)
    {
        _method = method;
        _path = path;
        _body = body;
        _bodyType = bodyType;
        _form = form;
        _query = query;
        _headers = headers;
        _key = key;
        _connection = connection;
        _credential = credential;
    }

    public static ProviderRequest Get(string path) => new(HttpMethod.Get, Relative(path), null, null, false, [], [], null, null);

    public static ProviderRequest Delete(string path) => new(HttpMethod.Delete, Relative(path), null, null, false, [], [], null, null);

    public static ProviderRequest Post(string path) => new(HttpMethod.Post, Relative(path), null, null, false, [], [], null, null);

    /// <summary>
    /// A post whose body is a form (<c>application/x-www-form-urlencoded</c>), as an OAuth token endpoint takes one: one of
    /// the vendor's records, each member a field named as the provider's wire names it and written as one value (a null one
    /// left out), never logged, as no body is.
    /// </summary>
    public static ProviderRequest PostForm<TForm>(string path, TForm form)
        where TForm : notnull
    {
        ArgumentNullException.ThrowIfNull(form);
        return new(HttpMethod.Post, Relative(path), form, typeof(TForm), true, [], [], null, null);
    }

    public static ProviderRequest Post<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Post, path, body);

    public static ProviderRequest Put<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Put, path, body);

    public static ProviderRequest Patch<TBody>(string path, TBody body)
        where TBody : notnull => With(HttpMethod.Patch, path, body);

    /// <summary>The same request with <paramref name="name"/>=<paramref name="value"/> on its query, escaped.</summary>
    public ProviderRequest WithQuery(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(_method, _path, _body, _bodyType, _form, [.. _query, new(name, value)], _headers, _key, _connection, _credential);
    }

    /// <summary>The same request with a header of the vendor's (a version, a request's id), never logged.</summary>
    public ProviderRequest WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(_method, _path, _body, _bodyType, _form, _query, [.. _headers, new(name, value)], _key, _connection, _credential);
    }

    /// <summary>
    /// The same request carrying <paramref name="key"/>, the vendor's idempotency key, in the header its
    /// <see cref="Acts.ByKey"/> action names: what makes every send of it one act at the vendor. Taken from what the
    /// operation was asked (an order's id, the operation's own key), never made where it's sent: a key made afresh is a
    /// new act each run. The request it's called on is unchanged: send what it returns.
    /// </summary>
    public ProviderRequest WithIdempotencyKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new(_method, _path, _body, _bodyType, _form, _query, _headers, key, _connection, _credential);
    }

    /// <summary>
    /// The same request naming the connection it's authenticated with (a tenant's own credential, the platform's), by the
    /// app's id for it, never the credential: a billed send's record keeps it, so the vendor's invoice for each credential is
    /// reconciled against the sends made with it. A request with none was made with the provider's own credentials, those
    /// configured where it's registered.
    /// </summary>
    public ProviderRequest WithConnection(string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        return _credential is null
            ? new(_method, _path, _body, _bodyType, _form, _query, _headers, _key, connection)
            : throw new InvalidOperationException("The request's credential names its connection already: send it WithCredential alone.");
    }

    /// <summary>
    /// The same request authenticated by <paramref name="credential"/>, chosen for this call (a tenant's own, the platform's):
    /// sent where the vendor reads it, never logged, and its connection named on a billed send's record as
    /// <see cref="WithConnection"/> names one.
    /// </summary>
    public ProviderRequest WithCredential(ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (_connection is not null || _credential is not null)
        {
            throw new InvalidOperationException("A request is sent with one connection: name it WithCredential alone.");
        }
        return new(_method, _path, _body, _bodyType, _form, _query, _headers, _key, credential.Connection, credential);
    }

    private static ProviderRequest With<TBody>(HttpMethod method, string path, TBody body)
        where TBody : notnull
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(method, Relative(path), body, typeof(TBody), false, [], [], null, null);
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
    /// repeats by one; and its connection, never a value it sends.
    /// </summary>
    /// <param name="sendId">A billed send's id, sent in its action's <c>SendIdHeader</c> where it names one.</param>
    internal ProviderSnapshot Snapshot(Uri baseAddress, JsonSerializerOptions wire, ProviderAction action, string provider, Guid? sendId = null)
    {
        KeyValuePair<string, string>[] queried = _credential is { Place: CredentialPlace.Query } inQuery ? [.. _query, new(inQuery.Name, inQuery.Value)] : _query;
        KeyValuePair<string, string>[] headers = _credential is { Place: CredentialPlace.Header } inHeader ? [.. _headers, new(inHeader.Name, inHeader.Value)] : _headers;
        if (_credential is { } held && (_headers.Any(h => string.Equals(h.Key, held.Name, StringComparison.OrdinalIgnoreCase))
            || (held.Place == CredentialPlace.Query && _query.Any(q => q.Key == held.Name))))
        {
            throw new InvalidOperationException($"{provider} {action.Name} sets {held.Name} by hand and sends its credential there too: send the credential alone.");
        }
        var query = string.Join('&', queried.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        var target = new Uri(baseAddress, query.Length == 0 ? _path : $"{_path}{(_path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{query}");
        if (!ProviderSnapshot.OnOrigin(target, baseAddress))
        {
            throw new InvalidOperationException(
                $"An action's path leads away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: escape what's put into a path (Uri.EscapeDataString).");
        }
        if (_bodyType is not null)
        {
            VendorRecords.Hold(_bodyType);
            if (_form)
            {
                VendorRecords.HoldForm(_bodyType);
            }
        }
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
        var body = _body is null ? null : _form ? Form(_body, _bodyType!, wire) : new ProviderBody(JsonSerializer.SerializeToUtf8Bytes(_body, _bodyType!, wire), Fields: null);
        if (_connection is { } connection && Sends(connection, body))
        {
            throw new InvalidOperationException(ProviderChecks.ConnectionSent.Format(provider, action.Name));
        }
        return new(_method, target, baseAddress, headers, Keyed(action, provider), body, sent, _connection);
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
                _ => throw new InvalidOperationException($"{type.Name}.{member.Name} is sent as a form's field, and the wire wrote it as {member.Value.ValueKind}: {VendorBodies.FormRefusal}."),
            };
            if (value is not null)
            {
                fields.Add(new(member.Name, value));
            }
        }
        var encoded = string.Join('&', fields.Select(f => $"{Escaped(f.Key)}={Escaped(f.Value)}"));
        return new(System.Text.Encoding.UTF8.GetBytes(encoded), fields);
    }

    private static string Escaped(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="connection"/> is a value the request sends where a credential goes (a header, a scheme's
    /// token, the query, a form's field): named by it, the record would keep the credential.
    /// </summary>
    private bool Sends(string connection, ProviderBody? body)
    {
        bool Is(string value) => string.Equals(value, connection, StringComparison.Ordinal)
            || (value.LastIndexOf(' ') is var space and >= 0 && string.Equals(value[(space + 1)..], connection, StringComparison.Ordinal));
        return _headers.Any(h => Is(h.Value)) || _query.Any(q => Is(q.Value)) || _key == connection || (_credential is { } credential && Is(credential.Value))
            || body?.Fields?.Any(f => Is(f.Value)) == true;
    }

    private KeyValuePair<string, string>? Keyed(ProviderAction action, string provider) => (action.KeyHeader, _key) switch
    {
        ({ } header, _) when _headers.Any(h => string.Equals(h.Key, header, StringComparison.OrdinalIgnoreCase)) =>
            throw new InvalidOperationException(ProviderChecks.KeyHeaderSetByHand.Format(provider, action.Name, header)),
        ({ } header, { } key) => new(header, key),
        (null, null) => null,
        ({ }, null) => throw new InvalidOperationException(ProviderChecks.KeyMissing.Format(provider, action.Name)),
        (null, { }) => throw new InvalidOperationException(ProviderChecks.KeyUnexpected.Format(provider, action.Name, action.Acts)),
    };
}

/// <summary>A request's body as it's sent on every attempt: its bytes, and a form's fields, null for JSON.</summary>
internal sealed record ProviderBody(byte[] Bytes, IReadOnlyList<KeyValuePair<string, string>>? Fields)
{
    public string MediaType => Fields is null ? "application/json" : "application/x-www-form-urlencoded";
}
