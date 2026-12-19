using System.ComponentModel;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Examples.Contracts;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Examples.Projection;

// begin-snippet: public-mcp-tools
// A tool outside clients already call by name is the product's contract, so the Projection names it and keeps it named
// however the operation behind it is renamed. It sends that operation through the pipeline as the request's caller.
public static class NotesTools
{
    public static IMcpServerBuilder WithNotesTools(this IMcpServerBuilder mcp, Func<ClaimsPrincipal?, Principal?> caller)
    {
        // Made with the Host's services, so the dispatcher is injected, never an argument the client is asked for.
        mcp.Services.AddSingleton(services => McpServerTool.Create(
            async (RequestContext<CallToolRequestParams> request, Dispatcher dispatcher, [Description("The tenant's key.")] string tenant,
                CancellationToken ct) => Answer(caller(request.User) is { } principal
                    ? await dispatcher.SendAsync(new CountNotes(tenant), principal, ct)
                    : Error.Unauthenticated("Sign in first.")),
            new McpServerToolCreateOptions { Name = "note_count", Description = "How many notes the tenant has.", Services = services }));
        return mcp;
    }

    // A failure is the problem /ops and Levee's own tools answer, so a client reads one shape whichever it called.
    private static CallToolResult Answer<T>(Result<T> result) => result.Error is { } error
        ? new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(
                ProblemView.From(error, Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString()), LeveeJson.Options) }],
        }
        : new() { Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result.Value, LeveeJson.Options) }] };
}
// end-snippet
