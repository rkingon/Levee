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
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A vendor's note, as its webhook posts it: which note, for which tenant, and what a test asks of its processing.</summary>
public sealed record InboundNote(string Id, string Tenant, string Text, string? Fail = null);

/// <summary>A Standard Webhooks source whose delivery writes a note, as the connection, in the step "note".</summary>
internal sealed class NoteSource : IInboundSource<InboundNote>
{
    public static readonly ConcurrentDictionary<Guid, int> Ran = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(InboundNote note, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var id = Guid.Parse(note.Id);
        Ran.AddOrUpdate(id, 1, (_, n) => n + 1);
        var created = await send.WriteAsync("note", new CreateNote(id, note.Tenant, note.Text), ct);
        if (!created.IsSuccess)
        {
            return created.Error;
        }
        return note.Fail switch
        {
            // Dies after its write committed, before the delivery settled: the next attempt is answered what the write committed.
            "after-write" when delivery.Attempt == 1 => throw new InvalidOperationException("The worker died after the write."),
            "always" => Error.Unavailable("probe.down", "The probe's dependency is down."),
            _ => Unit.Value,
        };
    }
}

/// <summary>
/// A vendor's webhook end to end, as the app's own role: a delivery kept before it's answered, processed once as its connection,
/// bound to where it was accepted, retried while it may pass and kept when it won't.
/// </summary>
public sealed class InboundTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The connections as the app keeps them: id to (tenant, namespace, key).
    private readonly ConcurrentDictionary<string, (string Tenant, string Namespace, byte[] Key)> _connections = new();

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private async Task<WebApplication> StartAsync(bool works = true, int maxAttempts = 3, string queue = "default", bool connectFails = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // One key ring for every Host, as a deployment's replicas share one.
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-tests");
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                    o.Queues["held"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o =>
        {
            o.MaxAttempts = maxAttempts;
            o.Queue = queue;
            o.Connect = (_, connection, _) => connectFails
                ? throw new InvalidOperationException("The connections' store is down.")
                : ValueTask.FromResult(_connections.TryGetValue(connection, out var c)
                    ? new InboundConnection(new Member($"{connection}@{c.Tenant}", c.Tenant), InboundBinding.InScope(c.Namespace, c.Tenant), new InboundMaterial(c.Key))
                    : null);
        });
        var app = builder.Build();
        app.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
        await app.StartAsync(Ct);
        return app;
    }

    private (string Connection, string Tenant, byte[] Key) Connect(string? tenant = null)
    {
        var connection = $"c{Guid.NewGuid():N}";
        tenant ??= $"t{Guid.CreateVersion7():N}";
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        _connections[connection] = (tenant, $"{connection}:1", key);
        return (connection, tenant, key);
    }

    private static HttpRequestMessage Signed(string connection, byte[] key, string body, string? eventId = null, long? at = null)
    {
        eventId ??= $"msg_{Guid.NewGuid():N}";
        var timestamp = (at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = Convert.ToBase64String(InboundSignatures.HmacSha256(key, Encoding.UTF8.GetBytes($"{eventId}.{timestamp}."), Encoding.UTF8.GetBytes(body)));
        return new HttpRequestMessage(HttpMethod.Post, $"/webhooks/notes/{connection}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { { "webhook-id", eventId }, { "webhook-timestamp", timestamp }, { "webhook-signature", $"v1,{signature}" } },
        };
    }

    private static string Note(Guid id, string tenant, string text = "from the vendor", string? fail = null) =>
        System.Text.Json.JsonSerializer.Serialize(new InboundNote(id.ToString(), tenant, text, fail), System.Text.Json.JsonSerializerOptions.Web);

    private Task<string> SettledAsync(string eventId) => Eventually(() => postgres.TextAsync(
        "select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = $1", eventId));

    private static async Task<string> Eventually(Func<Task<string>> read)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var value = await read();
        while (value == "" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            value = await read();
        }
        return value;
    }

    private Task<long> NotesAsync(Guid id) => postgres.CountAsync("select count(*) from notes where id = $1", id);

    [Fact]
    public async Task A_signed_delivery_is_kept_then_answered_and_processed_once_as_its_connection()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var body = Note(id, tenant);

        var first = await http.SendAsync(Signed(connection, key, body, "evt_once"), Ct);
        var again = await http.SendAsync(Signed(connection, key, body, "evt_once"), Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal("processed", await SettledAsync("evt_once"));
        Assert.Equal(1, await NotesAsync(id));
        Assert.Equal($"{connection}@{tenant}", await postgres.TextAsync("select subject from levee_audit where operation = 'notes.create' and input ->> 'id' = $1", id.ToString()));
        Assert.Equal("1", await postgres.TextAsync("select count(*)::text from levee_inbound where event_key = 'evt_once'"));
        Assert.Equal("", await postgres.TextAsync("select coalesce(payload, '') from levee_inbound where event_key = 'evt_once'"));
    }

    [Fact]
    public async Task A_delivery_that_isnt_signed_by_its_connection_or_names_none_is_refused_and_nothing_is_kept()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, _) = Connect();
        var body = Note(Guid.CreateVersion7(), tenant);

        var forged = await http.SendAsync(Signed(connection, System.Security.Cryptography.RandomNumberGenerator.GetBytes(24), body, "evt_forged"), Ct);
        var stale = await http.SendAsync(Signed(connection, _connections[connection].Key, body, "evt_stale", at: DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()), Ct);
        var unknown = await http.SendAsync(Signed("nobody", _connections[connection].Key, body, "evt_unknown"), Ct);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (forged.StatusCode, stale.StatusCode, unknown.StatusCode));
        Assert.Equal("0", await postgres.TextAsync("select count(*)::text from levee_inbound where event_key in ('evt_forged', 'evt_stale', 'evt_unknown')"));
    }

    [Fact]
    public async Task A_body_over_the_cap_is_413_and_a_connections_store_that_fails_is_503()
    {
        await using (var app = await StartAsync())
        {
            using var http = app.GetTestClient();
            var (connection, _, key) = Connect();
            var large = await http.SendAsync(Signed(connection, key, new string('x', 300 * 1024)), Ct);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        }
        await using (var app = await StartAsync(connectFails: true))
        {
            using var http = app.GetTestClient();
            var (connection, tenant, key) = Connect();
            var down = await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant)), Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        }
    }

    [Fact]
    public async Task A_payload_naming_another_tenant_is_refused_where_the_delivery_was_accepted()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, _, key) = Connect();
        var id = Guid.CreateVersion7();

        var sent = await http.SendAsync(Signed(connection, key, Note(id, $"t{Guid.CreateVersion7():N}"), "evt_elsewhere"), Ct);

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync("evt_elsewhere"));
        Assert.Equal(0, await NotesAsync(id));
    }

    [Fact]
    public async Task A_worker_that_dies_after_the_write_is_answered_what_it_committed_on_the_next_attempt()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(id, tenant, fail: "after-write"), "evt_after_write"), Ct);

        Assert.Equal("processed", await SettledAsync("evt_after_write"));
        Assert.Equal(2, NoteSource.Ran[id]);
        Assert.Equal(1, await NotesAsync(id));
        Assert.Equal("1", await postgres.TextAsync("select count(*)::text from levee_audit where operation = 'notes.create' and input ->> 'id' = $1", id.ToString()));
    }

    [Fact]
    public async Task A_failure_that_may_pass_is_retried_until_the_deliverys_attempts_are_spent_then_kept_failed()
    {
        await using var app = await StartAsync(maxAttempts: 2);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(id, tenant, fail: "always"), "evt_always"), Ct);

        Assert.Equal($"failed|{LeveeErrors.InboundAttemptsSpent}", await SettledAsync("evt_always"));
        Assert.Equal(2, NoteSource.Ran[id]);
        Assert.Equal("probe.down|sealed", await postgres.TextAsync(
            "select reason || '|' || case when payload is null then 'gone' else 'sealed' end from levee_inbound where event_key = 'evt_always'"));
    }

    [Fact]
    public async Task A_refusal_ends_the_delivery_with_its_code_and_runs_it_no_more()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(id, tenant, text: ""), "evt_empty"), Ct);

        Assert.Equal("refused|note.empty", await SettledAsync("evt_empty"));
        Assert.Equal(1, NoteSource.Ran[id]);
    }

    [Fact]
    public async Task A_connection_reassigned_before_its_delivery_is_processed_isnt_processed_as_its_new_owner()
    {
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        await using (var api = await StartAsync(works: false, queue: "held"))
        {
            using var http = api.GetTestClient();
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed(connection, key, Note(id, tenant), "evt_reassigned"), Ct)).StatusCode);
        }
        _connections[connection] = (tenant, $"{connection}:2", key);

        await using var worker = await StartAsync(queue: "held");

        Assert.Equal($"refused|{LeveeErrors.InboundBindingChanged}", await SettledAsync("evt_reassigned"));
        Assert.False(NoteSource.Ran.ContainsKey(id));
        Assert.Equal(0, await NotesAsync(id));
    }

    [Fact]
    public async Task A_delivery_whose_job_ended_before_it_settled_is_given_a_job_again_and_processed()
    {
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        await using (var api = await StartAsync(works: false, queue: "held"))
        {
            using var http = api.GetTestClient();
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed(connection, key, Note(id, tenant), "evt_cancelled"), Ct)).StatusCode);
        }
        await postgres.ExecuteAsync("""
            update oxbow_job set state = 'cancelled', finalized_at = now()
              where id = (select job_id from levee_inbound where event_key = 'evt_cancelled')
            """);
        await using var worker = await StartAsync(queue: "held");

        await InboundJobWorker.SettleAsync(worker.Services.GetRequiredService<Dispatcher>(), worker.Services.GetServices<InboundSource>(),
            worker.Services.GetRequiredService<JobTable>(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Ct);

        Assert.Equal("processed", await SettledAsync("evt_cancelled"));
        Assert.Equal(1, await NotesAsync(id));
    }

    [Fact]
    public async Task A_vendor_sending_one_event_several_times_at_once_is_answered_2xx_each_time_and_it_lands_once()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var body = Note(id, tenant);

        var sent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.SendAsync(Signed(connection, key, body, "evt_burst"), Ct)));

        Assert.All(sent, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal("processed", await SettledAsync("evt_burst"));
        Assert.Equal("1", await postgres.TextAsync("select count(*)::text from levee_inbound where event_key = 'evt_burst'"));
        Assert.Equal("1", await postgres.TextAsync("select count(*)::text from oxbow_job j join levee_inbound i on i.job_id = j.id where i.event_key = 'evt_burst'"));
        Assert.Equal(1, await NotesAsync(id));
    }

    [Fact]
    public async Task A_delivery_missing_the_id_its_signature_covers_is_refused()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var body = Note(Guid.CreateVersion7(), tenant);

        var request = Signed(connection, key, body, "evt_nameless");
        request.Headers.Remove("webhook-id");
        // Standard Webhooks signs the id, so one sent without it doesn't verify: refused, and nothing kept.
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(request, Ct)).StatusCode);
    }
}
