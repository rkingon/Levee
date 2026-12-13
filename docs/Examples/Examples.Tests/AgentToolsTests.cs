using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Examples.Adapters;
using Examples.Host;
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
        _postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Sql = $"""
                create table notes ("Id" uuid primary key, "Tenant" text not null, "Text" text not null, "CreatedAt" timestamptz not null,
                  levee_txid xid8 not null default pg_current_xact_id());
                {LeveeSchema.Isolation("notes", "Tenant")}
                {LeveeSchema.Feed("notes", "Id")}
                create table subscriptions ("Id" uuid primary key, "Tenant" text not null, "Monthly" numeric not null, "PaidThrough" date not null);
                {LeveeSchema.Isolation("subscriptions", "Tenant")}
                create table reminders ("Id" uuid primary key, "Tenant" text not null, "Job" bigint not null, "CalledOff" boolean not null);
                {LeveeSchema.Isolation("reminders", "Tenant")}
                create table bills ("Id" uuid primary key, "Tenant" text not null, "DueAt" timestamptz not null, "IssuedAt" timestamptz);
                {LeveeSchema.Isolation("bills", "Tenant")}
                create table teams (id uuid primary key, tenant text not null, name text not null);
                {LeveeSchema.Isolation("teams", "tenant")}
                create table team_members (id uuid primary key, team_id uuid not null references teams (id) on delete cascade, tenant text not null,
                  email text not null, lead boolean not null, rank text not null, unique (team_id, email));
                {LeveeSchema.Isolation("team_members", "tenant")}
                {LeveeSchema.ChildOf("team_members", "team_id", "teams", "id", "tenant")}
                create table tenant_connections ("Id" uuid primary key, "Tenant" text not null, "Account" bytea not null, "LedgerClient" bytea, "Enabled" boolean not null,
                  "WebhookKeyA" bytea, "WebhookKeyB" bytea, "NewestWebhookKeyIsB" boolean not null);
                {LeveeSchema.Isolation("tenant_connections", "Tenant")}
                create table text_lines ("Id" uuid primary key, "Organization" text not null, "Profile" text not null, "WebhookKeyA" bytea, "WebhookKeyB" bytea,
                  "NewestWebhookKeyIsB" boolean not null, "Enabled" boolean not null);
                {LeveeSchema.ParentIsolation("text_lines", "Organization")}
                create table platform_accounts ("Id" uuid primary key, "Vendor" text not null unique, "WebhookKeyA" bytea, "WebhookKeyB" bytea,
                  "NewestWebhookKeyIsB" boolean not null, "Enabled" boolean not null);
                {LeveeSchema.Shared("platform_accounts")}
                create table restore_attempts ("Id" uuid primary key, "Tenant" text not null, "Export" text not null, "Lines" integer not null, "TriedBy" text not null, "At" timestamptz not null);
                {LeveeSchema.Isolation("restore_attempts", "Tenant")}
                create table sent_messages ("Id" uuid primary key, "Connection" uuid not null, "Tenant" text not null, "AcmeId" text not null,
                  "SentAt" timestamptz not null, "Status" text not null, "Settled" boolean not null);
                {LeveeSchema.Isolation("sent_messages", "Tenant")}
                create table operators ("Id" uuid primary key, "Subject" text not null unique, "AddedAt" timestamptz not null);
                {LeveeSchema.Shared("operators")}
                create table campaigns ("Id" uuid primary key, "Tenant" text not null, "Name" text not null, "Rate" numeric not null,
                  "Allowance" numeric not null);
                {LeveeSchema.Isolation("campaigns", "Tenant")}
                create table tenant_webhooks ("Id" uuid primary key, "Tenant" text not null, "Endpoint" text not null, "SecretA" bytea, "SecretB" bytea,
                  "NewestSecretIsB" boolean not null);
                {LeveeSchema.Isolation("tenant_webhooks", "Tenant")}
                create table drive_connections ("Id" uuid primary key, "Tenant" text not null, "Member" text not null, "Attempt" uuid, "Grant" uuid not null);
                {LeveeSchema.Isolation("drive_connections", "Tenant")}
                create table onboarding_checklists ("Id" uuid primary key, "Tenant" text not null, "Title" text not null, "Done" boolean not null);
                {LeveeSchema.Isolation("onboarding_checklists", "Tenant")}
                create table sign_on_providers ("Id" uuid primary key, "Tenant" text not null, "Issuer" text not null, "ClientId" text not null, "Client" bytea);
                {LeveeSchema.Isolation("sign_on_providers", "Tenant")}
                create table sign_on_domains ("Id" uuid primary key, "Tenant" text not null, "Provider" uuid not null, "Name" text not null, "Verified" boolean not null,
                  unique ("Tenant", "Name"));
                create unique index sign_on_domains_one_verified on sign_on_domains ("Name") where "Verified";
                {LeveeSchema.Isolation("sign_on_domains", "Tenant")}
                {LeveeSchema.HoldAggregates(AppModel())}
                """,
        });

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>The app's model, as its migration's <c>HoldAggregates</c> reads it.</summary>
    private static Microsoft.EntityFrameworkCore.Metadata.IModel AppModel()
    {
        using var db = (AppDbContext)Activator.CreateInstance(typeof(AppDbContext), new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options)!;
        return db.Model;
    }

    [Fact]
    public async Task A_read_is_answered_as_the_sessions_agent()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:Name"] = "ops-agent",
            ["Providers:ShippingRates"] = "fixed",
            ["Providers:Payments"] = "acme",
            ["Providers:Mail"] = "acme",
            ["AcmePay:Url"] = "https://pay.acme.test/",
            ["AcmePay:Key"] = "key-1",
            ["Trials:Days"] = "14",
            ["AcmeLedger:Url"] = "https://ledger.acme.test/",
            ["AcmeLedger:TokenUrl"] = "https://auth.acme.test/oauth/token",
            ["AcmeLedger:ClientId"] = "client-1",
            ["AcmeLedger:ClientSecret"] = "secret-1",
            ["AcmeDrive:Url"] = "https://drive.acme.test/",
            ["AcmeDrive:TokenUrl"] = "https://auth.acme.test/oauth/token",
            ["AcmeDrive:ClientId"] = "client-1",
            ["AcmeDrive:ClientSecret"] = "secret-1",
            ["AcmeDrive:RedirectUrl"] = "https://app.acme.test/drive/callback",
            ["AcmeChat:Gateway"] = "wss://chat.acme.test/socket",
        }).Build();
        var logs = new Logs();
        var services = new ServiceCollection().AddLogging(b => b.AddProvider(logs));
        services.AddSingleton(_ => NpgsqlDataSource.Create(_postgres.App));
        services.AddDbContext<AppDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(configuration);
        services.AddLeveePostgres<AppDbContext>();
        services.AddSingleton<IAccessPolicy, AgentsRead>();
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
