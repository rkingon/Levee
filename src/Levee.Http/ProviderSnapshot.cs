using System.Net.Http.Headers;

namespace Levee.Http;

/// <summary>
/// A request as its action sent it, taken once: its body written once, so each attempt sends the same bytes and no record's
/// getter runs again; its headers the same on every attempt; a keyed action's key, which the wire's handler holds every
/// attempt to; and the origin it's held to.
/// </summary>
internal sealed class ProviderSnapshot(HttpMethod method, Uri target, Uri origin, KeyValuePair<string, string>[] headers, KeyValuePair<string, string>? key,
    ProviderBody? body, KeyValuePair<string, string>? sendId, ProviderCredential? credential, KeyValuePair<string, string>? bearer = null, Uri? shown = null)
{
    /// <summary>The address as it leaves for the vendor, its credential's query or path segment included.</summary>
    public Uri Target => target;

    /// <summary>
    /// The address every handler of the provider's, and .NET's own telemetry of the send (its <c>System.Net.Http</c>
    /// events log the path whole), is handed: a path credential's segment as the action's path names it,
    /// <c>{credential}</c>, put in only by <see cref="Place"/>, directly before the transport.
    /// </summary>
    public Uri Shown => shown ?? target;

    /// <summary>The provider's base address, which an action's path is under.</summary>
    public Uri Base => origin;

    /// <summary>The credential chosen for the call, or null for the provider's own, which its handlers add.</summary>
    public ProviderCredential? Credential => credential;

    /// <summary>The connection the request is authenticated with, as the app names it, or null for the provider's own.</summary>
    public string? Connection => credential?.Connection;

    /// <summary>A keyed action's header and the key it carries in it, or null for an action that sends none.</summary>
    public KeyValuePair<string, string>? Key => key;

    /// <summary>A billed action's send id header and the id it carries, or null where it names none.</summary>
    public KeyValuePair<string, string>? SendId => sendId;

    /// <summary>The message the typed client hands its <c>HttpClient</c>, which the provider's handlers send a copy of per attempt.</summary>
    public HttpRequestMessage Message()
    {
        var message = new HttpRequestMessage(method, Shown) { Content = Content() };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (name, value) in headers)
        {
            message.Headers.Add(name, value);
        }
        if (key is { } keyed)
        {
            message.Headers.Add(keyed.Key, keyed.Value);
        }
        if (sendId is { } id)
        {
            message.Headers.Add(id.Key, id.Value);
        }
        if (credential is { Place: CredentialPlace.Header } header)
        {
            message.Headers.TryAddWithoutValidation(header.Name, header.Value);
        }
        if (bearer is { } token)
        {
            message.Headers.TryAddWithoutValidation(token.Key, token.Value);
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
        var content = new ByteArrayContent(body.Bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(body.MediaType) { CharSet = "utf-8" };
        return content;
    }

    /// <summary>Whether <paramref name="address"/> is on the origin the request was held to: scheme, host and port.</summary>
    public bool OnOrigin(Uri? address) => OnOrigin(address, origin);

    /// <summary>
    /// Whether <paramref name="request"/> carries the key as it was taken, alone: the one value of its header, which no
    /// handler between rewrote, appended to or took away.
    /// </summary>
    public bool KeyHeld(HttpRequestMessage request) =>
        key is not { } keyed
        || (request.Headers.TryGetValues(keyed.Key, out var sent) && sent.ToArray() is [var only] && string.Equals(only, keyed.Value, StringComparison.Ordinal));

    /// <summary>Whether <paramref name="request"/> carries the send id as it was taken, alone, as its record names it.</summary>
    public bool SendIdHeld(HttpRequestMessage request) =>
        sendId is not { } id
        || (request.Headers.TryGetValues(id.Key, out var sent) && sent.ToArray() is [var only] && string.Equals(only, id.Value, StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="request"/> carries the per-call credential as it was taken: its header's one value, or the
    /// address it was resolved to, which holds it in the query, or its segment in the path, still where the path named it.
    /// A handler that authenticates the provider's own way and rewrites it would have the vendor authenticate another
    /// connection than the record names.
    /// </summary>
    public bool CredentialHeld(HttpRequestMessage request) => credential switch
    {
        null => true,
        { Place: CredentialPlace.Header } header => request.Headers.TryGetValues(header.Name, out var sent) && sent.ToArray() is [var only]
            && string.Equals(only, header.Value, StringComparison.Ordinal),
        _ => string.Equals(request.RequestUri?.AbsoluteUri, Shown.AbsoluteUri, StringComparison.Ordinal),
    };

    /// <summary>A path credential put into the address it leaves on, once it was held as it was taken.</summary>
    public void Place(HttpRequestMessage request)
    {
        if (credential is { Place: CredentialPlace.Path })
        {
            request.RequestUri = target;
        }
    }

    /// <summary>Where the credential goes, to name in a refusal: never its value.</summary>
    public string? CredentialName => credential switch
    {
        { Place: CredentialPlace.Path } => "the path",
        _ => credential?.Name,
    };

    /// <summary>The address as it was taken with <paramref name="value"/> as its path credential, to compare a send against: never to show.</summary>
    public string PathedWith(string value) =>
        Shown.AbsoluteUri.Replace(Uri.EscapeDataString(ProviderCredential.InPath), Uri.EscapeDataString(value), StringComparison.Ordinal);

    /// <summary>Whether <paramref name="request"/> carries the client-credentials token Levee had for it, alone, where its provider authenticates by one.</summary>
    public bool TokenHeld(HttpRequestMessage request) =>
        bearer is not { } token
        || (request.Headers.TryGetValues(token.Key, out var sent) && sent.ToArray() is [var only] && string.Equals(only, token.Value, StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="request"/> names no <c>Host</c> but its origin's: .NET sends an explicit one as is, its TLS
    /// server name too, and a shared ingress routes by it to whichever site it names.
    /// </summary>
    /// <remarks>Read as the writer sends it, raw: the parsed <c>Host</c> leaves out a second value, or one it can't parse, which still goes.</remarks>
    public bool HostHeld(HttpRequestMessage request) =>
        !request.Headers.NonValidated.TryGetValues("Host", out var raw)
        || (raw.Count == 1 && raw.First() is var host
            && (string.Equals(host, origin.Authority, StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, $"{origin.IdnHost}:{origin.Port}", StringComparison.OrdinalIgnoreCase)
                || (origin.IsDefaultPort && string.Equals(host, origin.IdnHost, StringComparison.OrdinalIgnoreCase))));

    public string Origin => origin.GetLeftPart(UriPartial.Authority);

    internal static bool OnOrigin(Uri? address, Uri origin) =>
        address is { IsAbsoluteUri: true } && Uri.Compare(address, origin, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;
}
