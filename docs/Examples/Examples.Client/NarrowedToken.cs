using System.Text.Json;

namespace Examples.Client;

public static class NarrowedToken
{
    // begin-snippet: registered-client-narrowed-token
    // A tenant's server's job that only reads asks for its read word alone: one client, a token of fewer words, never a
    // second client per word.
    public static async Task<string> AccessTokenAsync(HttpClient host, string clientId, string secret, IEnumerable<string> words,
        CancellationToken ct)
    {
        using var response = await host.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
            ["scope"] = string.Join(' ', words),
        }), ct);
        response.EnsureSuccessStatusCode();
        using var token = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return token.RootElement.GetProperty("access_token").GetString()!;
    }
    // end-snippet
}
