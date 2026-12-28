using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Oxbow;

namespace Levee.IntegrationTests;

/// <summary>An organization's inbound text, as its vendor posts it.</summary>
public sealed record ProbeText(string Conversation, string Keyword, string Body, string? Hold = null);

/// <summary>An organization's texts: routed once, recorded, then written into the project as a step, rerouted where the conversation is.</summary>
internal sealed class ProbeTextSource : IInboundSource<ProbeText>
{
    /// <summary>Released by a test once it has changed what the route would read, so the attempt that recorded it then dies.</summary>
    public static readonly ConcurrentDictionary<string, (TaskCompletionSource Routed, TaskCompletionSource Release)> Holds = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(ProbeText text, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var route = await send.DecideAsync("route", new RouteProbeText(text.Conversation, text.Keyword), r => r.Project is not null, ct);
        if (!route.IsSuccess)
        {
            return route.Error;
        }
        if (text.Hold is { } hold && delivery.Attempt == 1 && Holds.TryGetValue(hold, out var gate))
        {
            gate.Routed.TrySetResult();
            await gate.Release.Task.WaitAsync(ct);
            throw new InvalidOperationException("The worker died after its route was decided.");
        }
        var received = await send.WriteAsync("receive", new ReceiveProbeText(route.Value.Project!, delivery.EventId, text.Conversation, text.Body), ct);
        if (received.Error is { Code: "routing.elsewhere", Fields: { } held } && held["project"] is [var elsewhere])
        {
            received = await send.WriteAsync("receive-elsewhere", new ReceiveProbeText(elsewhere, delivery.EventId, text.Conversation, text.Body), ct);
        }
        return received.IsSuccess ? Unit.Value : received.Error;
    }
}

/// <summary>
/// The same texts, the vendor's account-wide: what no project of the organization's would take is declined before it's kept,
/// by a read at the organization's level, as its connection.
/// </summary>
internal sealed class ScreenedProbeTextSource : IInboundSource<ProbeText>, IInboundFilter<ProbeText>
{
    private readonly ProbeTextSource _texts = new();

    public string? EventId(InboundEnvelope envelope) => _texts.EventId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => _texts.Verify(envelope, material, now);

    public Task<Result<Unit>> DeliverAsync(ProbeText text, InboundDelivery delivery, InboundSender send, CancellationToken ct) => _texts.DeliverAsync(text, delivery, send, ct);

    public async Task<bool> KeepsAsync(ProbeText text, InboundArrival arrival, CancellationToken ct) =>
        (await arrival.ReadAsync(new RouteProbeText(text.Conversation, text.Keyword), ct)) is not { IsSuccess: true, Value.Project: null };
}

/// <summary>
/// An organization's webhook through the inbox, as the app's own role: kept, then routed at the organization's level and
/// written into its project, each held to the organization, a route decided once read back on every attempt after.
/// </summary>
public sealed class InboundParentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Acme = "acme";
    private const string Rocket = "rocket";
    private const string Comet = "comet";

    private static readonly byte[] Key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-parent-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_parent_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table org_keywords (id uuid primary key, organization_id text not null, word text not null, project text not null);
            {LeveeSchema.ParentIsolation("org_keywords", "organization_id")}
            create table plans (id uuid primary key, name text not null);
            {LeveeSchema.Shared("plans")}
            create table texts (id uuid primary key, project text not null, event_id text, body text not null);
            {LeveeSchema.PartitionIsolation("texts", "project")}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('{Rocket}', '{Acme}'), ('{Comet}', '{Acme}');
            insert into org_keywords values (gen_random_uuid(), '{Acme}', 'rocket', '{Rocket}'), (gen_random_uuid(), '{Acme}', 'comet', '{Comet}');
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task<object?> OwnerAsync(string owner, string sql, bool across = false)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        if (across)
        {
            // Row-level security binds the owner too.
            await using var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction);
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return value;
    }

    private static Task<object?> AcrossAsync(Database db, string sql) => OwnerAsync(db.Owner, sql, across: true);

    private async Task<WebApplication> StartAsync(Database db)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(db.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<ParentWorkDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<ParentWorkDb>();
        // The probes' context maps none of the roots the shared catalog's versioned operations edit, and none is sent here.
        builder.Services.RemoveAll<Microsoft.Extensions.Options.IValidateOptions<VersionedOperations>>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-parent-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IParentWorkHooks>(new ParentWorkHooks());
        builder.Services.AddSingleton<IAccessPolicy, ParentWorkAccess>();
        ValueTask<InboundConnection?> Connected(IServiceProvider _, string connection, CancellationToken __) => ValueTask.FromResult<InboundConnection?>(connection == "acme-line"
            ? new InboundConnection(new Connection($"connection-of-{Acme}", Acme), InboundBinding.UnderParent($"acme-line@{Acme}", Acme), new InboundMaterial(Key))
            : null);
        builder.Services.AddLeveeInbound<ProbeTextSource, ProbeText>("texts", o =>
        {
            o.MaxAttempts = 50;
            o.Connect = Connected;
        });
        builder.Services.AddLeveeInbound<ScreenedProbeTextSource, ProbeText>("screened-texts", o => o.Connect = Connected);
        var app = builder.Build();
        app.MapLeveeWebhook<ProbeTextSource>("/webhooks/texts/{connection}");
        app.MapLeveeWebhook<ScreenedProbeTextSource>("/webhooks/screened-texts/{connection}");
        await app.StartAsync(Ct);
        return app;
    }

    private static HttpRequestMessage Signed(string eventId, ProbeText text, string route = "texts")
    {
        var body = System.Text.Json.JsonSerializer.Serialize(text, System.Text.Json.JsonSerializerOptions.Web);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(Key, Encoding.UTF8.GetBytes($"{eventId}.{timestamp}."), Encoding.UTF8.GetBytes(body)));
        return new HttpRequestMessage(HttpMethod.Post, $"/webhooks/{route}/acme-line")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { { "webhook-id", eventId }, { "webhook-timestamp", timestamp }, { "webhook-signature", $"v1,{signature}" } },
        };
    }

    private static async Task<string> SettledAsync(Database db, string eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var state = (string)(await OwnerAsync(db.Owner,
                $"select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = '{eventId}'"))!;
            if (state != "" || DateTime.UtcNow > deadline)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
    }

    private static async Task<string> TextsAsync(Database db, string project) =>
        (string)(await AcrossAsync(db, $"select coalesce(string_agg(event_id, ',' order by event_id), '') from texts where project = '{project}'"))!;

    [Fact]
    public async Task A_text_is_routed_at_its_organizations_level_and_its_conversation_stays_where_it_began()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed("e1", new ProbeText("c1", "rocket", "first")), Ct)).StatusCode);
        Assert.Equal("processed", await SettledAsync(db, "e1"));
        // A keyword for another project, in a conversation begun in Rocket: it stays in Rocket.
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed("e2", new ProbeText("c1", "comet", "second")), Ct)).StatusCode);
        Assert.Equal("processed", await SettledAsync(db, "e2"));

        Assert.Equal(("e1,e2", ""), (await TextsAsync(db, Rocket), await TextsAsync(db, Comet)));
    }

    [Fact]
    public async Task A_text_with_no_route_yet_is_tried_again_until_one_decides_it()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed("e-later", new ProbeText("c-later", "launch", "hello")), Ct)).StatusCode);
        await Task.Delay(500, Ct);
        Assert.Equal("pending", (string)(await OwnerAsync(db.Owner, "select state from levee_inbound where event_key = 'e-later'"))!);
        await AcrossAsync(db, $"insert into org_keywords values (gen_random_uuid(), '{Acme}', 'launch', '{Comet}')");

        Assert.Equal("processed", await SettledAsync(db, "e-later"));
        Assert.Equal("e-later", await TextsAsync(db, Comet));
    }

    [Fact]
    public async Task A_route_decided_before_the_worker_died_is_the_route_its_next_attempt_takes()
    {
        var db = await DatabaseAsync();
        var hold = Guid.NewGuid().ToString();
        var gate = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        ProbeTextSource.Holds[hold] = gate;
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed("e-held", new ProbeText("c-held", "rocket", "held", hold)), Ct)).StatusCode);
        await gate.Item1.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // What the route would read now: Comet. What it decided: Rocket.
        await AcrossAsync(db, "update org_keywords set project = 'comet' where word = 'rocket'");
        gate.Item2.SetResult();

        Assert.Equal("processed", await SettledAsync(db, "e-held"));
        Assert.Equal(("e-held", ""), (await TextsAsync(db, Rocket), await TextsAsync(db, Comet)));
    }

    [Fact]
    public async Task An_organizations_filter_reads_at_its_level_and_declines_what_no_project_would_take()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();

        var routed = await http.SendAsync(Signed("e-screened", new ProbeText("c-screened", "rocket", "mine"), "screened-texts"), Ct);
        var unrouted = await http.SendAsync(Signed("e-unrouted", new ProbeText("c-unrouted", "nobody", "not mine"), "screened-texts"), Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (routed.StatusCode, unrouted.StatusCode));
        Assert.Equal("processed", await SettledAsync(db, "e-screened"));
        Assert.Equal("e-screened", await TextsAsync(db, Rocket));
        Assert.Equal(0L, (long)(await OwnerAsync(db.Owner, "select count(*) from levee_inbound where event_key = 'e-unrouted'"))!);
    }
}
