using Levee;
using Levee.Mcp;

namespace Examples.Host;

internal sealed record Agent(string Subject) : Principal(Subject);

internal static class Agents
{
    // begin-snippet: mcp-server
    // A tool per operation a client may call, sent through the dispatcher as the principal the request resolves to.
    public static IServiceCollection AddAgentTools(this IServiceCollection services)
    {
        services.AddMcpServer()
            .WithStdioServerTransport()
            .WithLeveeOperations(o =>
            {
                o.Principal = request => ValueTask.FromResult<Principal?>(request.User?.Identity?.Name is { } name ? new Agent(name) : null);
                o.Include = operation => operation.Effects == Effects.Read;
            });
        return services;
    }
    // end-snippet
}
