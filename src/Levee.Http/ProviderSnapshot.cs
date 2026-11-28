using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee.Http;

/// <summary>
/// A request as its action sent it, taken once: its body written once, so each attempt sends the same bytes and the log
/// redacts those bytes, never running a record's getter again; and the origin it's held to.
/// </summary>
internal sealed class ProviderSnapshot(HttpMethod method, Uri target, Uri origin, KeyValuePair<string, string>[] headers, byte[]? body, Type? bodyType)
{
    /// <summary>The message the typed client hands its <c>HttpClient</c>, which the provider's handlers send a copy of per attempt.</summary>
    public HttpRequestMessage Message()
    {
        var message = new HttpRequestMessage(method, target) { Content = Content() };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (name, value) in headers)
        {
            message.Headers.Add(name, value);
        }
        return message;
    }

    /// <summary>The body, afresh: content once sent is the attempt's.</summary>
    public HttpContent? Content()
    {
        if (body is null)
        {
            return null;
        }
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    /// <summary>Whether <paramref name="address"/> is on the origin the request was held to: scheme, host and port.</summary>
    public bool OnOrigin(Uri? address) => OnOrigin(address, origin);

    public string Origin => origin.GetLeftPart(UriPartial.Authority);

    internal static bool OnOrigin(Uri? address, Uri origin) =>
        address is { IsAbsoluteUri: true } && Uri.Compare(address, origin, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>The body as the log keeps it, from the bytes that were sent: every <see cref="SecretAttribute"/> and <see cref="PersonalAttribute"/> value replaced.</summary>
    public string? Redacted(JsonSerializerOptions wire) => body is null ? null : LeveeJson.RedactWritten(body, bodyType!, wire);
}
