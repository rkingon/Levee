using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Examples.Adapters;
using Examples.Host;
using Examples.Projection;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Npgsql;

namespace Examples.Tests;

/// <summary>The app's policy, as this test composes it: the session's agent may run, and is shown, what anyone may.</summary>
[Refuses("access.denied")]
internal sealed class AgentsRead : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(
        request.Principal is Agent && request.Operation.Access == "anyone" ? null : Error.Forbidden("access.denied", "Not for agents."));

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult(principal is Agent && operation.Access == "anyone");
}

/// <summary>The guide's MCP server answers tools/call: the session's agent, through the dispatcher, against Postgres.</summary>
public sealed class AgentToolsTests : IAsyncLifetime
{
    private LeveePostgres _postgres = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _postgres = await LeveePostgres.StartAsync(PipelineFixture.Migrated with
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? PipelineFixture.Migrated.Image,
        }, Ct);

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    [Fact]
    public async Task A_read_is_answered_as_the_sessions_agent()
    {
        var (services, configuration, logs) = Services();
        services.AddMcpServer().WithAgentTools(configuration);
        await using var provider = services.BuildServiceProvider();

        var toServer = new Pipe();
        var toClient = new Pipe();
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            provider.GetRequiredService<IOptions<McpServerOptions>>().Value, NullLoggerFactory.Instance, provider);
        var running = server.RunAsync(Ct);
        var send = toServer.Writer.AsStream();
        var answers = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);
        var id = Guid.NewGuid();

        await Line(send, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        await Answer(answers, 1);
        await Line(send, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await Line(send, """{"jsonrpc":"2.0","id":3,"method":"tools/list","params":{}}""");
        var tools = (await Answer(answers, 3)).GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        await Line(send, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"players_get","arguments":{"id":""" + $"\"{id}\"" + "}}}");
        var called = await Answer(answers, 2);

        var result = called.GetProperty("result");
        Assert.Contains("players_get", tools);
        Assert.DoesNotContain("notes_get", tools);
        Assert.False(result.TryGetProperty("isError", out var error) && error.GetBoolean(), string.Join("\n", logs.Lines));
        Assert.Equal(id.ToString(), result.GetProperty("structuredContent").GetProperty("id").GetString());
        await toServer.Writer.CompleteAsync();
        await running;
    }

    /// <summary>
    /// The product's own tool is listed beside Levee's asking only for its own argument, and answers a refusal with the problem
    /// /ops answers, through the same pipeline.
    /// </summary>
    [Fact]
    public async Task A_public_tool_asks_only_its_argument_and_answers_a_refusal_as_a_problem()
    {
        var (services, configuration, _) = Services();
        services.AddMcpServer().WithAgentTools(configuration).WithNotesTools(_ => new Agent("ops-agent"));
        await using var provider = services.BuildServiceProvider();

        var toServer = new Pipe();
        var toClient = new Pipe();
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            provider.GetRequiredService<IOptions<McpServerOptions>>().Value, NullLoggerFactory.Instance, provider);
        var running = server.RunAsync(Ct);
        var send = toServer.Writer.AsStream();
        var answers = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);

        await Line(send, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        await Answer(answers, 1);
        await Line(send, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await Line(send, """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        var tool = (await Answer(answers, 2)).GetProperty("result").GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "note_count");
        await Line(send, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"note_count","arguments":{"tenant":"acme"}}}""");
        var result = (await Answer(answers, 3)).GetProperty("result");

        Assert.Equal(["tenant"], tool.GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(r => r.GetString()));
        Assert.True(result.GetProperty("isError").GetBoolean());
        var problem = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
        Assert.Equal("access.denied", problem.GetProperty("code").GetString());
        Assert.Equal(403, problem.GetProperty("status").GetInt32());
        await toServer.Writer.CompleteAsync();
        await running;
    }

    private (ServiceCollection Services, IConfiguration Configuration, Logs Logs) Services()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:Name"] = "ops-agent",
            ["Providers:ShippingRates"] = "fixed",
            ["Providers:Payments"] = "acme",
            ["Providers:Mail"] = "acme",
            ["AcmeMail:Key"] = "mail-key-1",
            ["AcmeTexts:Key"] = "texts-key-1",
            ["AcmeVerify:Key"] = "verify-key-1",
            ["AcmePay:Url"] = "https://pay.acme.test/",
            ["AcmePay:Key"] = "key-1",
            ["Trials:Days"] = "14",
            ["AcmeLedger:Url"] = "https://ledger.acme.test/",
            ["AcmeLedger:TokenUrl"] = "https://auth.acme.test/oauth/token",
            ["AcmeLedger:ClientId"] = "client-1",
            ["AcmeLedger:ClientSecret"] = "secret-1",
            ["AcmeDrive:Url"] = "https://drive.acme.test/",
            ["AcmeDocs:Url"] = "https://docs.acme.test/",
            ["AcmeAgentDrive:Url"] = "https://drive.acme.test/",
            ["AcmeAgentDrive:AuthorizeUrl"] = "https://auth.acme.test/oauth/authorize",
            ["AcmeAgentDrive:TokenUrl"] = "https://auth.acme.test/oauth/token",
            ["AcmeAgentDrive:ClientId"] = "client-agents",
            ["AcmeAgentDrive:ClientSecret"] = "secret-agents",
            ["Billing:Url"] = "https://billing.contoso.test/ops",
            ["Billing:TokenUrl"] = "https://billing.contoso.test/connect/token",
            ["Billing:ClientId"] = "client-1",
            ["Billing:ClientSecret"] = "secret-1",
            ["AcmeAgentDrive:RedirectUrl"] = "https://app.acme.test/agents/drive/callback",
            ["AcmeDrive:AuthorizeUrl"] = "https://auth.acme.test/oauth/authorize",
            ["AcmeDrive:TokenUrl"] = "https://auth.acme.test/oauth/token",
            ["AcmeDrive:ClientId"] = "client-1",
            ["AcmeDrive:ClientSecret"] = "secret-1",
            ["AcmeDrive:RedirectUrl"] = "https://app.acme.test/drive/callback",
            ["AcmeChat:Gateway"] = "wss://chat.acme.test/socket",
        }).Build();
        var logs = new Logs();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddSingleton(_ => NpgsqlDataSource.Create(_postgres.App));
        services.AddDbContext<AppDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(configuration);
        services.AddLeveePostgres<AppDbContext>();
        services.AddSingleton<IAccessPolicy, AgentsRead>();
        return (services, configuration, logs);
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
                return message;
            }
        }
        throw new InvalidOperationException($"The server closed before answering {id}.");
    }
}

internal sealed class Logs : ILoggerProvider
{
    public List<string> Lines { get; } = [];
    public ILogger CreateLogger(string categoryName) => new Line(this);
    public void Dispose() { }
    private sealed class Line(Logs logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs.Lines) { logs.Lines.Add($"{logLevel}: {formatter(state, exception)} {exception}"); }
        }
    }
}
