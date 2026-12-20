using System.Net.Http.Json;
using System.Text.Json;
using Levee;
using Levee.Mcp;

namespace Examples.Host;

public static class RemoteAgents
{
    // begin-snippet: mcp-remote-server
    // A server beside the agent, with no dispatcher of its own: each call and each listing goes to the platform's /ops on
    // the client the agent's key was set on, and a failure comes back as the platform's own error, internal and its trace
    // too. operations is absolute, where the platform maps /ops, its path base included (https://platform.example/api/ops).
    public static IMcpServerBuilder WithPlatformTools(this IMcpServerBuilder mcp, HttpClient platform, Uri operations) =>
        mcp.WithLeveeOperations(o =>
        {
            o.Catalog = Examples.Contracts.LeveeCatalog.Catalog;
            o.Send = async (request, name, input, ct) =>
            {
                using var post = new HttpRequestMessage(HttpMethod.Post, new Uri($"{operations.AbsoluteUri.TrimEnd('/')}/{name}"))
                {
                    Content = JsonContent.Create(input),
                };
                return await SendAsync(platform, post, ct);
            };
            o.List = async (request, ct) =>
            {
                using var get = new HttpRequestMessage(HttpMethod.Get, operations);
                return await SendAsync(platform, get, ct);
            };
        });

    private static async Task<Result<JsonElement>> SendAsync(HttpClient platform, HttpRequestMessage request, CancellationToken ct)
    {
        // Headers first: a failure's body is read by Error.FromResponseAsync, which keeps its Retry-After if the body breaks off.
        using var response = await platform.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            return await Error.FromResponseAsync(response, ct);
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
    // end-snippet
}
