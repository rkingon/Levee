using System.Net.Http.Headers;

namespace Levee.Http;

/// <summary>
/// A request as its action sent it, taken once: its body written once, so each attempt sends the same bytes and no record's
/// getter runs again; its headers the same on every attempt; a keyed action's key, which the wire's handler holds every
/// attempt to; and the origin it's held to.
/// </summary>
internal sealed class ProviderSnapshot(HttpMethod method, Uri target, Uri origin, KeyValuePair<string, string>[] headers, HeldKey? key,
    ProviderBody? body, KeyValuePair<string, string>? sendId, ProviderCredential? credential, KeyValuePair<string, string>? bearer = null, Uri? shown = null,
    string? connection = null, OpenedEndpoint? endpoint = null, TakenMessage? taken = null, string? handed = null)
{
    public HttpMethod Method => method;

    /// <summary>The tenant's endpoint it's sent to, or null for its vendor's address.</summary>
    public OpenedEndpoint? Endpoint => endpoint;

    /// <summary>
    /// Whether its credential's headers go on only at the last handler before the wire, and come off again before control
    /// returns: a send to a tenant's endpoint, whose credential no handler of anyone's is to see.
    /// </summary>
    private bool PlacedAtTheWire => endpoint is not null && credential is { Place: CredentialPlace.Header };

    /// <summary>The address as it leaves for the vendor, its credential's query or path segment included.</summary>
    public Uri Target => target;

    /// <summary>
    /// The address every handler of the provider's, and .NET's own telemetry of the send (its <c>System.Net.Http</c>
    /// events log the path whole), is handed: a path credential's segment as the action's path names it,
    /// <c>{credential}</c>, put in only by <see cref="PlaceAsync"/>, directly before the transport.
    /// </summary>
    public Uri Shown => shown ?? target;

    /// <summary>The provider's base address, which an action's path is under.</summary>
    public Uri Base => origin;

    /// <summary>The credential chosen for the call, or null for the provider's own, which its handlers add.</summary>
    public ProviderCredential? Credential => credential;

    /// <summary>
    /// The connection the request is authenticated with, as the app names it (its credential's, or the connection whose client
    /// had its token), or null for the provider's own.
    /// </summary>
    public string? Connection => credential?.Connection ?? connection;

    /// <summary>A keyed action's key as the vendor is sent it and where it goes, or null for an action that sends none.</summary>
    public HeldKey? Key => key;

    /// <summary>The key the action was handed (<c>WithIdempotencyKey</c>), which the vendor's is made of; an <see cref="Acts.Once"/> action's marker's.</summary>
    public string? Handed => handed;

    /// <summary>The headers its action set, in order: never its key's, its send id's or its credential's, which go on apart.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers => headers;

    /// <summary>A billed action's send id header and the id it carries, or null where it names none.</summary>
    public KeyValuePair<string, string>? SendId => sendId;

    /// <summary>Whether its answer is streamed as server-sent events, which it asks for.</summary>
    public bool Streamed { get; set; }

    /// <summary>Its body as sent, written once; null for none.</summary>
    public ProviderBody? Body => body;

    /// <summary>The record the action handed its request as its body, before it was written; null for none, and for a taken request.</summary>
    public object? Typed { get; set; }

    /// <summary>The type <see cref="Typed"/> was handed as.</summary>
    public Type? TypedType { get; set; }

    /// <summary>The message the typed client hands its <c>HttpClient</c>, which the provider's handlers send a copy of per attempt.</summary>
    public HttpRequestMessage Message()
    {
        var message = new HttpRequestMessage(method, Shown) { Content = Content() };
        // A taken request's headers and version are as its maker set them, none added and none refused.
        if (taken is not null)
        {
            message.Version = taken.Version;
            message.VersionPolicy = taken.VersionPolicy;
        }
        else if (!headers.Any(h => string.Equals(h.Key, "Accept", StringComparison.OrdinalIgnoreCase)))
        {
            // An action's own Accept (a document it reads as bytes) stands alone: beside the default, a vendor that negotiates could pick JSON.
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(Streamed ? "text/event-stream" : "application/json"));
        }
        foreach (var (name, value) in headers)
        {
            if (taken is not null)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }
            else
            {
                message.Headers.Add(name, value);
            }
        }
        if (key is { At.Place: KeyPlace.Header } keyed)
        {
            message.Headers.Add(keyed.At.Name, keyed.Value);
        }
        if (sendId is { } id)
        {
            message.Headers.Add(id.Key, id.Value);
        }
        if (credential is { Place: CredentialPlace.Header } header && !PlacedAtTheWire)
        {
            foreach (var (name, value) in header.Parts)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }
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
        if (body.Headers is { } taken)
        {
            foreach (var (name, value) in taken.Where(h => !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)))
            {
                content.Headers.TryAddWithoutValidation(name, value);
            }
            return content;
        }
        content.Headers.ContentType = body.ContentType is { } type ? MediaTypeHeaderValue.Parse(type) : new MediaTypeHeaderValue(body.MediaType) { CharSet = "utf-8" };
        return content;
    }

    /// <summary>Whether <paramref name="address"/> is on the origin the request was held to: scheme, host and port.</summary>
    public bool OnOrigin(Uri? address) => OnOrigin(address, origin);

    /// <summary>
    /// Whether <paramref name="request"/> carries the key as it was taken, alone: the one value of its header, or the one
    /// occurrence of its query parameter, which no handler between rewrote, appended to or took away. A key in the body is
    /// held by <see cref="BodyHeldAsync"/>.
    /// </summary>
    public bool KeyHeld(HttpRequestMessage request) => key switch
    {
        { At.Place: KeyPlace.Header } header => request.Headers.TryGetValues(header.At.Name, out var sent) && sent.ToArray() is [var only]
            && string.Equals(only, header.Value, StringComparison.Ordinal),
        { At.Place: KeyPlace.Query } query => Queried(request.RequestUri, query.At.Name) is [var only] && string.Equals(only, query.Value, StringComparison.Ordinal),
        _ => true,
    };

    /// <summary>
    /// Whether <paramref name="request"/> sends the body as it was written, its bytes and what they are, where it carries
    /// the action's key: a handler that rewrote it would send another key, or none.
    /// </summary>
    public async Task<bool> BodyHeldAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (key is not { At.Place: KeyPlace.Member } || body is null)
        {
            return true;
        }
        if (body.Headers is { } taken)
        {
            if (request.Content is not { } sent || !SameHeaders(sent.Headers, taken))
            {
                return false;
            }
            await sent.LoadIntoBufferAsync(ct);
            return (await sent.ReadAsByteArrayAsync(ct)).AsSpan().SequenceEqual(body.Bytes);
        }
        if (request.Content is not { } content
            || content.Headers.ContentType is not { } type
            || !string.Equals(type.MediaType, body.MediaType, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(type.CharSet, "utf-8", StringComparison.OrdinalIgnoreCase)
            || type.Parameters.Count != 1)
        {
            return false;
        }
        // Buffered first, so content a handler made of a stream is still there to send once it's read.
        await content.LoadIntoBufferAsync(ct);
        return (await content.ReadAsByteArrayAsync(ct)).AsSpan().SequenceEqual(body.Bytes);
    }

    /// <summary>Whether a taken body's content headers are as it was taken, its length apart (set as it's sent).</summary>
    private static bool SameHeaders(HttpContentHeaders sent, KeyValuePair<string, string>[] taken)
    {
        static IEnumerable<string> Lines(IEnumerable<KeyValuePair<string, string>> headers) => headers
            .Where(h => !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(h => $"{h.Key.ToLowerInvariant()}: {h.Value}")
            .Order(StringComparer.Ordinal);
        return Lines(sent.NonValidated.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v)))).SequenceEqual(Lines(taken));
    }

    /// <summary>A signed send's <c>webhook-id</c> as it was taken: its key, or the id minted for the call.</summary>
    private string? SignedId => credential is { Place: CredentialPlace.Signed }
        ? headers.Where(h => Signing.IsId(h.Key)).Select(h => h.Value).FirstOrDefault() ?? key?.Value
        : null;

    /// <summary>Whether <paramref name="request"/> carries a signed send's <c>webhook-id</c> as it was taken, alone: the id its signature covers.</summary>
    public bool SignedIdHeld(HttpRequestMessage request) =>
        SignedId is not { } id
        || (request.Headers.TryGetValues(Signing.Id, out var sent) && sent.ToArray() is [var only] && string.Equals(only, id, StringComparison.Ordinal));

    /// <summary>Whether <paramref name="request"/> carries the send id as it was taken, alone, as its record names it.</summary>
    public bool SendIdHeld(HttpRequestMessage request) =>
        sendId is not { } id
        || (request.Headers.TryGetValues(id.Key, out var sent) && sent.ToArray() is [var only] && string.Equals(only, id.Value, StringComparison.Ordinal));

    /// <summary>
    /// Where <paramref name="request"/> no longer carries the per-call credential as it was taken, to name in a refusal, or
    /// null where it does: each header's one value, or the address it was resolved to, which holds it in the query, or its
    /// segment in the path, still where the path named it. A handler that authenticates the provider's own way and
    /// rewrites any part would have the vendor authenticate another connection than the record names.
    /// </summary>
    public string? CredentialUnheld(HttpRequestMessage request) => credential switch
    {
        null or { Place: CredentialPlace.Signed } => null,
        { Place: CredentialPlace.Header } header when PlacedAtTheWire => header.Parts.Select(p => p.Name).FirstOrDefault(request.Headers.Contains),
        { Place: CredentialPlace.Header } header => header.Parts
            .Where(p => !(request.Headers.TryGetValues(p.Name, out var sent) && sent.ToArray() is [var only] && string.Equals(only, p.Value, StringComparison.Ordinal)))
            .Select(p => p.Name)
            .FirstOrDefault(),
        _ => string.Equals(request.RequestUri?.AbsoluteUri, Shown.AbsoluteUri, StringComparison.Ordinal) ? null : CredentialName,
    };

    /// <summary>
    /// What's put on only as it leaves, once it was held as it was taken: a path credential, or a tenant's endpoint's URL, into
    /// the address; an endpoint's credential's headers; a signed send's timestamp and signature, over the body as it's sent.
    /// </summary>
    public async Task PlaceAsync(HttpRequestMessage request, DateTimeOffset now, CancellationToken ct)
    {
        if (credential is { Place: CredentialPlace.Path } || endpoint is not null)
        {
            request.RequestUri = target;
        }
        if (PlacedAtTheWire)
        {
            foreach (var (name, value) in credential!.Parts)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
        if (credential is { Place: CredentialPlace.Signed } signed)
        {
            request.Headers.Remove(Signing.Timestamp);
            request.Headers.Remove(Signing.Signature);
            var id = SignedId!;
            var timestamp = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] sent = [];
            if (request.Content is { } content)
            {
                await content.LoadIntoBufferAsync(ct);
                sent = await content.ReadAsByteArrayAsync(ct);
            }
            request.Headers.TryAddWithoutValidation(Signing.Timestamp, timestamp);
            request.Headers.TryAddWithoutValidation(Signing.Signature, Signing.Sign(id, timestamp, sent, signed.Parts.Select(p => p.Value)));
        }
    }

    /// <summary>What <see cref="PlaceAsync"/> put on taken off again, so no handler above the wire sees it after it returns.</summary>
    public void Unplace(HttpRequestMessage request)
    {
        if (credential is { Place: CredentialPlace.Path } || endpoint is not null)
        {
            request.RequestUri = Shown;
        }
        if (PlacedAtTheWire)
        {
            foreach (var name in credential!.Parts.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                request.Headers.Remove(name);
            }
        }
    }

    /// <summary>
    /// A header a send to a tenant's endpoint carries that its action didn't send (a default header of its client, a
    /// handler's), to name in a refusal, or null: nothing of the platform's goes to a host the tenant chose.
    /// </summary>
    public string? HeaderAdded(HttpRequestMessage request)
    {
        if (endpoint is null)
        {
            return null;
        }
        using var prepared = Message();
        var expected = prepared.Headers.SelectMany(h => h.Value.Select(v => (Name: h.Key.ToLowerInvariant(), Value: v))).ToList();
        foreach (var (name, values) in request.Headers.NonValidated)
        {
            // A signed send's are set again as it leaves; an unsigned one's are the platform's, held as any other.
            if (credential is { Place: CredentialPlace.Signed }
                && (name.Equals(Signing.Timestamp, StringComparison.OrdinalIgnoreCase) || name.Equals(Signing.Signature, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            foreach (var value in values)
            {
                if (!expected.Remove((name.ToLowerInvariant(), value)))
                {
                    return name;
                }
            }
        }
        return null;
    }

    /// <summary>Where the credential goes, to name in a refusal: its headers' names, never a value.</summary>
    public string? CredentialName => credential switch
    {
        { Place: CredentialPlace.Path } => "the path",
        { } held => string.Join(" and ", held.Parts.Select(p => p.Name)),
        _ => null,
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

    /// <summary>Every value of the query parameter <paramref name="name"/> in <paramref name="address"/>, unescaped, as a vendor reads them.</summary>
    internal static string[] Queried(Uri? address, string name) => address is { IsAbsoluteUri: true } ? Queried(address.Query, name) : [];

    /// <summary>Every value of the parameter <paramref name="name"/> in a query's text (with or without its <c>?</c>), unescaped.</summary>
    internal static string[] Queried(string query, string name) =>
        [.. query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => Unescaped(pair[0]) == name)
            .Select(pair => pair.Length == 2 ? Unescaped(pair[1]) : "")];

    // A vendor's server reads a + in a query as a space, as a form's.
    private static string Unescaped(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
}

/// <summary>A keyed action's key as it was taken, and where it goes.</summary>
internal sealed record HeldKey(ActionKey At, string Value);
