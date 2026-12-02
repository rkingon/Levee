using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Levee.Generated;
using Levee.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Levee.Tests;

/// <summary>A caller granted operations by name, as an app grants a client its scopes.</summary>
public sealed record Granted(string Subject, params string[] Operations) : Principal(Subject);

/// <summary>Grants each caller its own operations, and lists them alone.</summary>
[Refuses("access.unknown")]
internal sealed class ListingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Granted g && g.Operations.Contains(request.Operation.Name) ? null : Error.Forbidden("access.unknown", "Not granted."));

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult(principal is Granted g && g.Operations.Contains(operation.Name));
}

/// <summary>The same grants, listing nothing of its own.</summary>
[Refuses("access.unknown")]
internal sealed class GrantingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Granted g && g.Operations.Contains(request.Operation.Name) ? null : Error.Forbidden("access.unknown", "Not granted."));
}

[Refuses("access.unknown")]
internal sealed class BrokenListing : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        throw new InvalidOperationException("The policy's bug.");
}

/// <summary>tools/list over a real MCP session: what the caller's grants list, and nothing a listing could leak to another.</summary>
public sealed class McpListingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Ours = ["probe_echo", "probe_remember", "probe_refuse", "probe_sneak", "platform_reset"];

    [Fact]
    public async Task A_caller_with_a_narrow_grant_lists_only_what_it_may_call()
    {
        var answers = await Exchange(new ListingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo")), List());

        var listed = answers[0].GetProperty("result");
        Assert.Equal(["probe_echo"], Names(listed).Where(Ours.Contains));
        Assert.Equal("private", listed.GetProperty("cacheScope").GetString());
    }

    [Fact]
    public async Task An_app_whose_policy_doesnt_list_lists_every_tool_as_before_asking_no_one()
    {
        var answers = await Exchange(new GrantingAccess(), _ => throw new InvalidOperationException("Nobody is asked who lists."), List());

        var listed = answers[0].GetProperty("result");
        Assert.Equal(Ours.Order(), Names(listed).Where(Ours.Contains).Order());
        Assert.False(listed.TryGetProperty("cacheScope", out _));
    }

    [Fact]
    public async Task A_hidden_tool_called_anyway_is_refused_as_it_is_where_nothing_is_hidden()
    {
        static ValueTask<Principal?> Agent(RequestContext<CallToolRequestParams> _) => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo"));

        var hidden = await Exchange(new ListingAccess(), Agent, Call("platform_reset"));
        var listed = await Exchange(new GrantingAccess(), Agent, Call("platform_reset"));

        Assert.Equal(Problem(listed[0]), Problem(hidden[0]));
        Assert.Equal("access.unknown", Problem(hidden[0]));
    }

    [Fact]
    public async Task Each_listing_is_its_callers_own_in_one_session()
    {
        var callers = new Queue<Principal?>([new Granted("a", "probe.echo"), new Granted("b", "probe.sneak"), null]);

        var answers = await Exchange(new ListingAccess(), _ => ValueTask.FromResult(callers.Dequeue()), List(), List(), List());

        Assert.Equal(["probe_echo"], Names(answers[0].GetProperty("result")).Where(Ours.Contains));
        Assert.Equal(["probe_sneak"], Names(answers[1].GetProperty("result")).Where(Ours.Contains));
        Assert.DoesNotContain(Names(answers[2].GetProperty("result")), Ours.Contains);
    }

    [Fact]
    public async Task A_listing_whose_caller_or_policy_fails_answers_an_error_never_every_tool()
    {
        var lookup = await Exchange(new ListingAccess(), _ => throw new TimeoutException("The identity store."), List());
        var policy = await Exchange(new BrokenListing(), _ => ValueTask.FromResult<Principal?>(new Granted("agent")), List());

        Assert.Contains(LeveeErrors.CallerUnconfirmed, lookup[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("\"code\":\"internal\"", policy[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private static string List() => """{"method":"tools/list","params":{}}""";

    private static string Call(string tool) => """{"method":"tools/call","params":{"name":""" + JsonSerializer.Serialize(tool) + ""","arguments":{}}}""";

    private static IEnumerable<string> Names(JsonElement listed) => listed.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!);

    private static string? Problem(JsonElement answer)
    {
        var result = answer.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        return JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.GetProperty("code").GetString();
    }

    /// <summary>Each request in one session, answered in order, after the handshake.</summary>
    private static async Task<List<JsonElement>> Exchange(IAccessPolicy policy, Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>> principal,
        params string[] requests)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Store())
            .AddSingleton(policy)
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Probe:Greeter", "en")]).Build());
        services.AddLogging();
        services.AddMcpServer().WithLeveeOperations(principal);
        await using var provider = services.BuildServiceProvider();
        var toServer = new Pipe();
        var toClient = new Pipe();
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            provider.GetRequiredService<IOptions<McpServerOptions>>().Value, NullLoggerFactory.Instance, provider);
        var running = server.RunAsync(Ct);
        var send = toServer.Writer.AsStream();
        var answers = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);

        await Line(send, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        await Answer(answers, 0);
        await Line(send, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        List<JsonElement> answered = [];
        for (var i = 0; i < requests.Length; i++)
        {
            await Line(send, $$"""{"jsonrpc":"2.0","id":{{i + 1}},{{requests[i][1..]}}""");
            answered.Add(await Answer(answers, i + 1));
        }
        await toServer.Writer.CompleteAsync();
        await running;
        return answered;
    }

    private static async Task Line(Stream to, string json)
    {
        await to.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), Ct);
        await to.FlushAsync(Ct);
    }

    private static async Task<JsonElement> Answer(StreamReader from, int id)
    {
        while (await from.ReadLineAsync(Ct) is { } line)
        {
            var message = JsonDocument.Parse(line).RootElement;
            if (message.TryGetProperty("id", out var answered) && answered.GetInt32() == id)
            {
                return message.Clone();
            }
        }
        throw new InvalidOperationException($"The server closed before answering {id}.");
    }
}
