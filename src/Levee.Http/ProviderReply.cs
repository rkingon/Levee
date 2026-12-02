using System.Net;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// A vendor's answer, handed to its action to read: whatever Levee doesn't answer itself (a rate limit, a refusal for now, a
/// 5xx). Its body is read only into one of the vendor's records, never as text, so the record is what the vendor is held to.
/// </summary>
public sealed class ProviderReply
{
    private readonly ProviderCall _call;
    private readonly HttpResponseMessage _response;
    private readonly byte[] _body;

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
    /// The body as <typeparamref name="T"/>, one of the vendor's records, read by the provider's strict wire, so the record is
    /// its schema: a body that isn't one (a required member missing, a null the record doesn't allow, what isn't JSON) is
    /// <see cref="LeveeErrors.ProviderUnexpectedResponse"/>. <see cref="Unit"/> reads nothing, whatever was sent.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Whatever reading a vendor's body throws is the vendor's answer refused, never text to repeat.")]
    public Result<T> Read<T>()
        where T : notnull
    {
        if (typeof(T) == typeof(Unit))
        {
            return (T)(object)Unit.Value;
        }
        VendorRecords.Hold(typeof(T));
        T? value;
        try
        {
            value = JsonSerializer.Deserialize<T>(_body, _call.Provider.Wire);
        }
        // Whatever reading it throws (the wire's refusal, a converter's, a record's constructor refusing a value) was thrown
        // by what the vendor sent, and its message and path may quote it: no body is logged, so neither is that. The caller
        // hears only that it wasn't read, and the log its record and the failure's type.
        catch (Exception e)
        {
            _call.Unread(typeof(T), e);
            return Unexpected($"its body isn't {typeof(T).Name}");
        }
        if (value is null)
        {
            return Unexpected($"its body is null, not {typeof(T).Name}");
        }
        return value;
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
}
