using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>
/// Another platform's catalog as it serves it to one client: the client's credentials exchanged for a token, then
/// <c>GET {operations}/catalog</c> as that client. Nothing either answered is ever printed, nor the secret or the token: a
/// failure says its status and its fix.
/// </summary>
internal static class PlatformCatalog
{
    private const int MostBytes = 64 * 1024 * 1024;

    // RFC 6749 §5.2's codes: the one part of a token endpoint's refusal that's safe to repeat, since it's one of these.
    private static readonly string[] Refusals = ["invalid_request", "invalid_client", "invalid_grant", "unauthorized_client", "unsupported_grant_type", "invalid_scope"];

    public static async Task<string> FetchAsync(string name, Connection connection, string clientId, string clientSecret, HttpMessageHandler? wire, CancellationToken ct)
    {
        using var http = new HttpClient(wire ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: wire is null)
        {
            Timeout = TimeSpan.FromSeconds(100),
            MaxResponseContentBufferSize = MostBytes,
        };
        var token = await TokenAsync(http, connection.TokenUrl, clientId, clientSecret, ct);
        var at = new Uri(connection.Url, "catalog");
        using var request = new HttpRequestMessage(HttpMethod.Get, at);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await SendAsync(http, request, at, ct);
        if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            return await response.Content.ReadAsStringAsync(ct);
        }
        throw new CliException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                $"{at} refused {name}'s client ({(int)response.StatusCode}), though its token was issued. Fix: have the platform grant that client its operations; or name where they're served, --url <their address>.",
            HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed =>
                $"{at} answered {(int)response.StatusCode} and no catalog: the platform serves its operations elsewhere, or its Levee is older than the catalog it would serve. "
                + "Fix: name where it serves them, --url <their address>; or connect from its committed catalog, --catalog <its catalog.json>, with --access for each word its client was granted.",
            var status => $"{at} answered {(int)status}. Fix: run it again once the platform answers.",
        });
    }

    private static async Task<string> TokenAsync(HttpClient http, Uri endpoint, string clientId, string clientSecret, CancellationToken ct)
    {
        // As the provider client sends it: what's exchanged here is what's exchanged when the app runs.
        static string Encoded(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Encoded(clientId)}:{Encoded(clientSecret)}")));
        using var response = await SendAsync(http, request, endpoint, ct);
        var answer = await MembersAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.OK && answer.GetValueOrDefault("access_token") is { Length: > 0 } token
            && string.Equals(answer.GetValueOrDefault("token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) && token.All(c => c is > ' ' and < '\u007f'))
        {
            return token;
        }
        var why = Array.Find(Refusals, r => r == answer.GetValueOrDefault("error"));
        throw new CliException($"{endpoint} answered {(int)response.StatusCode}{(why is null ? "" : $", {why},")} and no token. "
            + "Fix: check the client's id and secret are the ones the platform issued, and that its token endpoint is there; name another with --token-url <its address>.");
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage request, Uri at, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new CliException($"{at} couldn't be reached ({(e is HttpRequestException { HttpRequestError: var error } ? error.ToString() : "it didn't answer in time")}). Fix: check the address, and that it answers from here over https with a certificate this machine trusts.");
        }
    }

    /// <summary>The text members of a JSON object, or none where the body isn't one.</summary>
    private static async Task<Dictionary<string, string?>> MembersAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return body.RootElement.ValueKind != JsonValueKind.Object ? []
                : body.RootElement.EnumerateObject().Where(m => m.Value.ValueKind == JsonValueKind.String).DistinctBy(m => m.Name, StringComparer.Ordinal)
                    .ToDictionary(m => m.Name, m => m.Value.GetString(), StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
