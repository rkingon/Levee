using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// What an action sends: a method, a path under its provider's base address, a query, headers, a body that's one of the
/// vendor's records, written by the provider's wire, and, for a keyed action, the vendor's idempotency key.
/// </summary>
public sealed class ProviderRequest
{
    private readonly HttpMethod _method;
    private readonly string _path;
    private readonly object? _body;
    private readonly Type? _bodyType;
    private readonly KeyValuePair<string, string>[] _query;
    private readonly KeyValuePair<string, string>[] _headers;
    private readonly string? _key;

    private ProviderRequest(HttpMethod method, string path, object? body, Type? bodyType, KeyValuePair<string, string>[] query,
        KeyValuePair<string, string>[] headers, string? key)
    {
        _method = method;
        _path = path;
        _body = body;
        _bodyType = bodyType;
        _query = query;
        _headers = headers;
        _key = key;
    }

    public static ProviderRequest Get(string path) => new(HttpMethod.Get, Relative(path), null, null, [], [], null);

    public static ProviderRequest Delete(string path) => new(HttpMethod.Delete, Relative(path), null, null, [], [], null);

    public static ProviderRequest Post(string path) => new(HttpMethod.Post, Relative(path), null, null, [], [], null);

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
        return new(_method, _path, _body, _bodyType, [.. _query, new(name, value)], _headers, _key);
    }

    /// <summary>The same request with a header of the vendor's (a version, a request's id), never logged.</summary>
    public ProviderRequest WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(_method, _path, _body, _bodyType, _query, [.. _headers, new(name, value)], _key);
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
        return new(_method, _path, _body, _bodyType, _query, _headers, key);
    }

    private static ProviderRequest With<TBody>(HttpMethod method, string path, TBody body)
        where TBody : notnull
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(method, Relative(path), body, typeof(TBody), [], [], null);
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
    /// body one of the vendor's records, written once, so every attempt sends the same bytes; and its key where the action
    /// repeats by one.
    /// </summary>
    internal ProviderSnapshot Snapshot(Uri baseAddress, JsonSerializerOptions wire, ProviderAction action, string provider)
    {
        var query = string.Join('&', _query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        var target = new Uri(baseAddress, query.Length == 0 ? _path : $"{_path}{(_path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{query}");
        if (!ProviderSnapshot.OnOrigin(target, baseAddress))
        {
            throw new InvalidOperationException(
                $"An action's path leads away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: escape what's put into a path (Uri.EscapeDataString).");
        }
        if (_bodyType is not null)
        {
            VendorRecords.Hold(_bodyType);
        }
        return new(_method, target, baseAddress, _headers, Keyed(action, provider), _body is null ? null : JsonSerializer.SerializeToUtf8Bytes(_body, _bodyType!, wire));
    }

    private KeyValuePair<string, string>? Keyed(ProviderAction action, string provider) => (action.KeyHeader, _key) switch
    {
        ({ } header, _) when _headers.Any(h => string.Equals(h.Key, header, StringComparison.OrdinalIgnoreCase)) => throw new InvalidOperationException(
            $"{provider} {action.Name} sends its key in {header}, and was sent with that header set by WithHeader: a key has one value, the one it's held to. "
            + "Fix: send the key WithIdempotencyKey(...) alone."),
        ({ } header, { } key) => new(header, key),
        (null, null) => null,
        ({ }, null) => throw new InvalidOperationException(
            $"{provider} {action.Name} is held to its key, and was sent with none: every send of it (a retry, a job's, a run after a crash) would be a new act at the vendor. "
            + "Fix: send it WithIdempotencyKey(sendId), the send id taken from what the operation was asked (its job's input), the same on every run."),
        (null, { }) => throw new InvalidOperationException(
            $"{provider} {action.Name} acts {action.Acts}, and was sent with an idempotency key, which it has no header for. "
            + "Fix: if the vendor holds it to the key, declare it [ProviderAction(..., Acts.ByKey)]; otherwise send no key."),
    };
}
