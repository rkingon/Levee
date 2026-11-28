using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// What an action sends: a method, a path under its provider's base address, a query, headers, and a body that's one of the
/// vendor's records, written by the provider's wire and logged as its marks redact it.
/// </summary>
public sealed class ProviderRequest
{
    private readonly HttpMethod _method;
    private readonly string _path;
    private readonly object? _body;
    private readonly Type? _bodyType;
    private readonly KeyValuePair<string, string>[] _query;
    private readonly KeyValuePair<string, string>[] _headers;

    private ProviderRequest(HttpMethod method, string path, object? body, Type? bodyType, KeyValuePair<string, string>[] query,
        KeyValuePair<string, string>[] headers)
    {
        _method = method;
        _path = path;
        _body = body;
        _bodyType = bodyType;
        _query = query;
        _headers = headers;
    }

    public static ProviderRequest Get(string path) => new(HttpMethod.Get, Relative(path), null, null, [], []);

    public static ProviderRequest Delete(string path) => new(HttpMethod.Delete, Relative(path), null, null, [], []);

    public static ProviderRequest Post(string path) => new(HttpMethod.Post, Relative(path), null, null, [], []);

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
        return new(_method, _path, _body, _bodyType, [.. _query, new(name, value)], _headers);
    }

    /// <summary>The same request with a header of the vendor's (its idempotency key, a version), never logged.</summary>
    public ProviderRequest WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(_method, _path, _body, _bodyType, _query, [.. _headers, new(name, value)]);
    }

    private static ProviderRequest With<TBody>(HttpMethod method, string path, TBody body)
        where TBody : notnull
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(method, Relative(path), body, typeof(TBody), [], []);
    }

    private static string Relative(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Uri.TryCreate(path, UriKind.Relative, out _)
            ? path
            : throw new ArgumentException($"'{path}' isn't a path under the provider's base address: an action names a relative path, and its provider's registration the address.", nameof(path));
    }

    /// <summary>
    /// The request, sent only to its provider's origin. Held on the address as resolved, not the path as written: a path
    /// becomes another host in ways no reading of the text foresees (<c>" //host"</c>, trimmed and resolved), and the
    /// provider's credentials go wherever the request does.
    /// </summary>
    internal HttpRequestMessage ToMessage(Uri baseAddress, JsonSerializerOptions wire)
    {
        var query = string.Join('&', _query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        var target = new Uri(baseAddress, query.Length == 0 ? _path : $"{_path}{(_path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{query}");
        if (Uri.Compare(target, baseAddress, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new InvalidOperationException(
                $"An action's path leads away from its provider's origin, {baseAddress.GetLeftPart(UriPartial.Authority)}: escape what's put into a path (Uri.EscapeDataString).");
        }
        var message = new HttpRequestMessage(_method, target);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (name, value) in _headers)
        {
            message.Headers.Add(name, value);
        }
        if (_body is not null)
        {
            message.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(_body, _bodyType!, wire));
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }
        return message;
    }

    /// <summary>The body as the log keeps it: every <see cref="SecretAttribute"/> and <see cref="PersonalAttribute"/> value replaced.</summary>
    internal string? Redacted(JsonSerializerOptions wire) => _body is null ? null : LeveeJson.Redact(_body, _bodyType!, wire);
}
