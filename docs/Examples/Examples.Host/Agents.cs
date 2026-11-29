using Levee;
using Levee.Mcp;

namespace Examples.Host;

public sealed record Agent(string Subject) : Principal(Subject);

public static class Agents
{
    // begin-snippet: mcp-server
    // Over stdio the server is a process the operator's agent launches, so the session has one caller, named where it's
    // launched (Agent:Name); a server over HTTP resolves each request's own user instead (request.User).
    public static IServiceCollection AddAgentTools(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMcpServer()
            .WithStdioServerTransport()
            .WithAgentTools(configuration);
        return services;
    }

    public static IMcpServerBuilder WithAgentTools(this IMcpServerBuilder mcp, IConfiguration configuration)
    {
        var agent = new Agent(configuration["Agent:Name"] ?? throw new InvalidOperationException("Agent:Name is who this session's calls run as."));
        return mcp.WithLeveeOperations(o =>
        {
            o.Principal = _ => ValueTask.FromResult<Principal?>(agent);
            o.Include = operation => operation.Effects == Effects.Read;
        });
    }
    // end-snippet
}
