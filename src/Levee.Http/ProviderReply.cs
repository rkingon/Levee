using System.Net;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// A vendor's answer, handed to its action to read: whatever Levee doesn't answer itself (a rate limit, a refusal for now, a
/// 5xx). Its body is read only into one of the vendor's records, never as text, so what's logged of it is what the record's
/// marks redact.
/// </summary>
public sealed class ProviderReply
{
    private readonly ProviderCall _call;
    private readonly HttpResponseMessage _response;
    private readonly byte[] _body;
    private (object Value, Type Type)? _read;

    internal ProviderReply(ProviderCall call, HttpResponseMessage response, byte[] body)
    {
        _call = call;
        _response = response;
        _body = body;
    }

    public HttpStatusCode Status => _response.StatusCode;

    /// <summary>The first value of a header the vendor sent (a <c>Location</c>, its request's id), or null.</summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _response.Headers.TryGetValues(name, out var values) || _response.Content.Headers.TryGetValues(name, out values)
            ? values.FirstOrDefault()
            : null;
    }

    /// <summary>
    /// The body as <typeparamref name="T"/>, read by the provider's strict wire, so the record is its schema: a body that isn't
    /// one (a required member missing, a null the record doesn't allow, what isn't JSON) is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. <see cref="Unit"/> reads nothing, whatever was sent.
    /// </summary>
    public Result<T> Read<T>()
        where T : notnull
    {
        if (typeof(T) == typeof(Unit))
        {
            return (T)(object)Unit.Value;
        }
        T? value;
        try
        {
            value = JsonSerializer.Deserialize<T>(_body, _call.Provider.Wire);
        }
        // A record that validates in its constructor refuses the value as an argument, or a format.
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException or OverflowException)
        {
            // The caller hears only that it wasn't read: where, and why, may hold the body's data, so only the log has them, masked.
            _call.Unread(typeof(T), e);
            return Unexpected($"its body isn't {typeof(T).Name}");
        }
        if (value is null)
        {
            return Unexpected($"its body is null, not {typeof(T).Name}");
        }
        _read = (value, typeof(T));
        return value;
    }

    /// <summary>
    /// The answer isn't one the action reads (a status it doesn't expect, a record its values break):
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>, which repeating can't help.
    /// </summary>
    public Error Unexpected(string? why = null) => _call.Unexpected(Status, why);

    /// <summary>What was read, as the log keeps it; null when nothing was.</summary>
    internal string? Redacted() => _read is { } read ? LeveeJson.Redact(read.Value, read.Type, _call.Provider.Wire) : null;
}
