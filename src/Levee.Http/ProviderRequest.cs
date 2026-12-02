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
    private KeyValuePair<string, string>[] _query = [];
    private KeyValuePair<string, string>[] _headers = [];
    private string? _key;
    private ProviderCredential? _credential;
    private ProviderCredentialExchange? _exchange;

    private ProviderRequest(HttpMethod method, string path, object? body = null, Type? bodyType = null, bool form = false)
    {
        _method = method;
        _path = path;
        _body = body;
        _bodyType = bodyType;
        _form = form;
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
    };

    public static ProviderRequest Get(string path) => new(HttpMethod.Get, Relative(path));

    public static ProviderRequest Delete(string path) => new(HttpMethod.Delete, Relative(path));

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
    /// The same request carrying <paramref name="key"/>, the vendor's idempotency key, in the header its
    /// <see cref="Acts.ByKey"/> action names: what makes every send of it one act at the vendor. Taken from what the
    /// operation was asked (an order's id, the operation's own key), never made where it's sent: a key made afresh is a
    /// new act each run. The request it's called on is unchanged: send what it returns.
    /// </summary>
    public ProviderRequest WithIdempotencyKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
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

    /// <summary>The app's exchange for the call's credential, where it's had per send.</summary>
    internal ProviderCredentialExchange? Exchange => _exchange;

    /// <summary>The request with the credential its exchange had for one send.</summary>
    internal ProviderRequest Had(ProviderCredential credential) => new(_method, _path, _body, _bodyType, _form)
    {
        _query = _query, _headers = _headers, _key = _key, _credential = credential,
    };

    /// <summary>
    /// Whether it carries a credential of the action's own: one <see cref="WithCredential(ProviderCredential)"/> made, an
    /// exchange, or an Authorization header set by hand.
    /// </summary>
    internal bool Authenticated => _credential is not null || _exchange is not null
        || _headers.Any(h => string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase));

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
    internal ProviderSnapshot Snapshot(Uri baseAddress, JsonSerializerOptions wire, ProviderAction action, string provider, Guid? sendId = null, string? token = null,
        ProviderBody? written = null)
    {
        if (token is not null && Authenticated)
        {
            throw new InvalidOperationException(ClientCredentialsChecks.CredentialOfItsOwn.Format(provider, action.Name));
        }
        KeyValuePair<string, string>[] queried = _credential is { Place: CredentialPlace.Query } inQuery ? [.. _query, new(inQuery.Name, inQuery.Value)] : _query;
        if (_credential is { } held && (_headers.Any(h => string.Equals(h.Key, held.Name, StringComparison.OrdinalIgnoreCase))
            || (held.Place == CredentialPlace.Query && _query.Any(q => q.Key == held.Name))))
        {
            throw new InvalidOperationException(ProviderChecks.CredentialSetByHand.Format(provider, action.Name, held.Name));
        }
        var query = string.Join('&', queried.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        string Addressed(string path) => query.Length == 0 ? path : $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{query}";
        var target = new Uri(baseAddress, Addressed(Pathed(action, provider)));
        if (!ProviderSnapshot.OnOrigin(target, baseAddress))
        {
            throw new InvalidOperationException(
                $"An action's path leads away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: escape what's put into a path (Uri.EscapeDataString).");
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
        var body = written ?? Written(wire);
        KeyValuePair<string, string>? bearer = token is null ? null : new("Authorization", $"Bearer {token}");
        Uri? shown = null;
        if (_credential is { Place: CredentialPlace.Path } inPath)
        {
            // Resolved, a path can lose its segment (one of dots after it climbs over it): held to the address it sends.
            shown = new Uri(baseAddress, Addressed(_path));
            var placeholder = Uri.EscapeDataString(ProviderCredential.InPath);
            if (shown.AbsoluteUri.Split(placeholder).Length != 2
                || !string.Equals(shown.AbsoluteUri.Replace(placeholder, Uri.EscapeDataString(inPath.Value), StringComparison.Ordinal), target.AbsoluteUri, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(ProviderChecks.CredentialPathUnplaced.Format(provider, action.Name, inPath.Connection));
            }
        }
        return new(_method, target, baseAddress, _headers, Keyed(action, provider), body, sent, _credential, bearer, shown);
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
            ({ Place: CredentialPlace.Path } held, _) when once => _path.Replace(ProviderCredential.InPath, Uri.EscapeDataString(held.Value), StringComparison.Ordinal),
            ({ Place: CredentialPlace.Path } held, _) => throw new InvalidOperationException(ProviderChecks.CredentialPathUnplaced.Format(provider, action.Name, held.Connection)),
            (_, false) => _path,
            _ => throw new InvalidOperationException(ProviderChecks.CredentialPlaceholderUnfilled.Format(provider, action.Name)),
        };
    }

    /// <summary>Its body, one of the vendor's records, as the provider's wire writes it: held to the rule for a body, then written once.</summary>
    internal ProviderBody? Written(JsonSerializerOptions wire)
    {
        if (_bodyType is not null)
        {
            VendorRecords.Hold(_bodyType);
            if (_form)
            {
                VendorRecords.HoldForm(_bodyType);
            }
        }
        return _body is null ? null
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

/// <summary>A request's body as it's sent on every attempt: its bytes, and what they are.</summary>
internal sealed record ProviderBody(byte[] Bytes, string MediaType);
