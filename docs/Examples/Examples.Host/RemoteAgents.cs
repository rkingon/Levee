using System.Net.Http.Json;
using System.Text.Json;
using Levee;
using Levee.Mcp;

namespace Examples.Host;

public static class RemoteAgents
{
    // begin-snippet: mcp-remote-server
    // A server beside the agent, with no dispatcher of its own: each call and each listing goes to the platform's /ops on
    // the client the agent's key was set on, and a failure comes back as the platform's own error, internal and its trace too.
    public static IMcpServerBuilder WithPlatformTools(this IMcpServerBuilder mcp, HttpClient platform) =>
        mcp.WithLeveeOperations(o =>
        {
            o.Catalog = Examples.Contracts.LeveeCatalog.Catalog;
            o.Send = async (request, name, input, ct) =>
            {
                using var response = await platform.PostAsJsonAsync(new Uri($"/ops/{name}", UriKind.Relative), input, ct);
                return await ReadAsync(response, ct);
            };
            o.List = async (request, ct) =>
            {
                using var response = await platform.GetAsync(new Uri("/ops", UriKind.Relative), ct);
                return await ReadAsync(response, ct);
            };
        });

    private static async Task<Result<JsonElement>> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            return await Error.FromResponseAsync(response, ct);
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
    // end-snippet
}
