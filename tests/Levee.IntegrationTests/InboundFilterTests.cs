using System.Collections.Concurrent;
using System.Net;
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
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A source that filters what it keeps, as the app's own role: a delivery it declines is answered 2xx and keeps nothing; one it
/// doesn't decide in time, that throws, or whose lookup fails or reaches past a read, is kept and processed as any.
/// </summary>
public sealed class InboundFilterTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Source = "screened-notes";

    private readonly ConcurrentDictionary<string, (string Tenant, byte[] Key)> _connections = new();

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-filter-keys");

    public void Dispose() => _keys.Delete(recursive: true);

    private const string DevToken = "run-token";

    /// <param name="dev">Handed dev's collector, as <c>dotnet levee dev</c> hands a Host it runs in Development.</param>
    private async Task<WebApplication> StartAsync(Logs? logs = null, TimeSpan? timeout = null, int? atOnce = null, bool dev = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-filter-tests");
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o => o.Queues["default"] = new QueueOptions { MaxWorkers = 4 })
            .AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        if (dev)
        {
            builder.Services.AddSingleton(new DevHandoff(new Uri("http://127.0.0.1:9/"), DevToken));
        }
        builder.Services.AddLeveeInbound<ScreenedNoteSource, ScreenedNote>(Source, o =>
        {
            o.FilterTimeout = timeout ?? TimeSpan.FromMilliseconds(500);
            if (atOnce is { } bound)
            {
                o.FiltersAtOnce = bound;
            }
            o.Connect = (_, connection, _) => ValueTask.FromResult(_connections.TryGetValue(connection, out var c)
                ? new InboundConnection(new Member($"{connection}@{c.Tenant}", c.Tenant), InboundBinding.InScope($"{connection}:1", c.Tenant), new InboundMaterial(c.Key))
                : null);
        });
        var app = builder.Build();
        app.MapLeveeWebhook<ScreenedNoteSource>("/webhooks/screened/{connection}");
        await app.StartAsync(Ct);
        return app;
    }

    private (string Connection, string Tenant, byte[] Key) Connect()
    {
        var connection = $"c{Guid.NewGuid():N}";
        var tenant = $"t{Guid.CreateVersion7():N}";
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        _connections[connection] = (tenant, key);
        return (connection, tenant, key);
    }

    private static HttpRequestMessage Signed(string connection, byte[] key, string body, string eventId) =>
        Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/screened/{connection}", key, body, eventId);

    private static string Note(Guid id, string tenant, string filter, string text = "from the vendor") =>
        System.Text.Json.JsonSerializer.Serialize(new ScreenedNote(id.ToString(), tenant, text, filter), System.Text.Json.JsonSerializerOptions.Web);

    private Task<long> KeptAsync(string eventId) => postgres.CountAsync("select count(*) from levee_inbound where source = $1 and event_key = $2", Source, eventId);

    private Task<long> JobsAsync(string eventId) => postgres.CountAsync(
        "select count(*) from oxbow_job j join levee_inbound i on (j.args->>'receipt')::uuid = i.id where i.event_key = $1", eventId);

    // A processing job no inbox row names: what a declined delivery's job would be.
    private Task<long> OrphanJobsAsync() => postgres.CountAsync(
        "select count(*) from oxbow_job j where j.kind = 'levee_inbound' and not exists (select 1 from levee_inbound i where i.id = (j.args->>'receipt')::uuid)");

    private Task<long> NotesAsync(Guid id) => postgres.CountAsync("select count(*) from notes where id = $1", id);

    private async Task<string> SettledAsync(string eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var state = await postgres.TextAsync(
                "select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = $1", eventId);
            if (state != "" || DateTime.UtcNow > deadline)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
    }

    /// <summary>What a delivery's answer, its row and its processing came to: kept ones settle processed, their note written once.</summary>
    private async Task<(HttpStatusCode Status, long Kept, string Settled, long Notes)> PostAsync(HttpClient http, string filter, string? text = null,
        Action<HttpRequestMessage>? with = null)
    {
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var eventId = $"evt_{Guid.NewGuid():N}";
        using var request = Signed(connection, key, Note(id, tenant, filter, text ?? "from the vendor"), eventId);
        with?.Invoke(request);
        using var answered = await http.SendAsync(request, Ct);
        var kept = await KeptAsync(eventId);
        return (answered.StatusCode, kept, kept == 0 ? "" : await SettledAsync(eventId), await NotesAsync(id));
    }

    [Fact]
    public async Task A_declined_delivery_is_answered_2xx_and_keeps_no_row_marker_or_job()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        using var declined = await http.SendAsync(Signed(connection, key, Note(id, tenant, "decline"), "evt_declined"), Ct);
        using var again = await http.SendAsync(Signed(connection, key, Note(id, tenant, "decline"), "evt_declined"), Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (declined.StatusCode, again.StatusCode));
        // No dedupe marker either: the vendor's copy is asked again, and declined again.
        Assert.Equal(2, ScreenedNoteSource.Asked[id.ToString()]);
        Assert.Equal((0, 0, 0), (await KeptAsync("evt_declined"), await JobsAsync("evt_declined"), await OrphanJobsAsync()));
        await Task.Delay(300, Ct);
        Assert.Equal(0, await NotesAsync(id));
    }

    [Fact]
    public async Task A_kept_delivery_is_processed_as_without_a_filter_and_its_copy_is_still_a_duplicate()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        using var first = await http.SendAsync(Signed(connection, key, Note(id, tenant, "keep"), "evt_kept"), Ct);
        using var copy = await http.SendAsync(Signed(connection, key, Note(id, tenant, "keep"), "evt_kept"), Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, copy.StatusCode));
        Assert.Equal("processed", await SettledAsync("evt_kept"));
        Assert.Equal((1, 1), (await KeptAsync("evt_kept"), await NotesAsync(id)));
    }

    [Fact]
    public async Task A_replay_dev_signs_goes_through_the_filter_and_says_it_was_declined()
    {
        await using var app = await StartAsync(dev: true);
        using var http = app.GetTestClient();
        var (connection, tenant, _) = Connect();
        var id = Guid.CreateVersion7();
        var path = $"/webhooks/screened/{connection}";
        var bytes = System.Text.Encoding.UTF8.GetBytes(Note(id, tenant, "decline"));
        using var replay = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        replay.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        replay.Headers.Add(DevReplay.Header, DevReplay.Mark(DevToken, DateTimeOffset.UtcNow, DevReplay.Nonce(), "localhost", path, fixture: false, bytes, []));

        using var answered = await http.SendAsync(replay, Ct);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("declined", answered.Headers.GetValues(DevReplay.InboxAnswer).Single());
        Assert.Equal(1, ScreenedNoteSource.Asked[id.ToString()]);
    }

    [Fact]
    public async Task A_forged_or_unsigned_delivery_is_refused_before_its_filter_runs()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, _) = Connect();
        var id = Guid.CreateVersion7();

        using var forged = await http.SendAsync(Signed(connection, System.Security.Cryptography.RandomNumberGenerator.GetBytes(24), Note(id, tenant, "decline"), "evt_forged"), Ct);
        using var unsigned = await http.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/webhooks/screened/{connection}")
        {
            Content = new StringContent(Note(id, tenant, "decline"), System.Text.Encoding.UTF8, "application/json"),
        }, Ct);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (forged.StatusCode, unsigned.StatusCode));
        Assert.False(ScreenedNoteSource.Asked.ContainsKey(id.ToString()));
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("failed-read")]
    [InlineData("failed-read-true")]
    [InlineData("enqueue-caught")]
    [InlineData("write")]
    [InlineData("write-caught")]
    [InlineData("nested-write")]
    [InlineData("nested-enqueue")]
    [InlineData("nested-throw")]
    public async Task A_filter_that_throws_or_whose_lookup_fails_or_reaches_past_a_read_keeps_its_delivery(string filter)
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();

        var (status, kept, settled, notes) = await PostAsync(http, filter);

        // The note is the hook's write alone: nothing the filter tried wrote it, or queued a job that would.
        Assert.Equal((HttpStatusCode.OK, 1, "processed", 1), (status, kept, settled, notes));
    }

    [Theory]
    [InlineData("block")]
    [InlineData("late-false")]
    public async Task A_filter_that_doesnt_decide_in_time_keeps_its_delivery_promptly(string filter)
    {
        await using var app = await StartAsync(timeout: TimeSpan.FromMilliseconds(200));
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var gate = ScreenedNoteSource.Gates[id.ToString()] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Answered while the filter still blocks: its gate opens only after.
        using var answered = await http.SendAsync(Signed(connection, key, Note(id, tenant, filter), $"evt_{filter}_{id:N}"), Ct);
        gate.SetResult();

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("processed", await SettledAsync($"evt_{filter}_{id:N}"));
        Assert.Equal(1, await NotesAsync(id));
    }

    [Fact]
    public async Task A_filter_that_returns_before_its_lookup_ends_keeps_its_delivery()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var gate = ScreenedNoteSource.Gates[id.ToString()] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var answered = await http.SendAsync(Signed(connection, key, Note(id, tenant, "unfinished"), "evt_unfinished_" + id.ToString("N")), Ct);
        gate.SetResult();

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal(1, await KeptAsync("evt_unfinished_" + id.ToString("N")));
        // Processed by this Host, whose settings hold its connection: left to the next test's, it's refused there and counted in its trace.
        Assert.Equal("processed", await SettledAsync("evt_unfinished_" + id.ToString("N")));
    }

    [Fact]
    public async Task A_read_the_filter_left_running_is_cancelled_and_lets_its_unit_go()
    {
        await using var app = await StartAsync(atOnce: 2);
        using var http = app.GetTestClient();

        var left = await PostAsync(http, "unfinished-token");
        // A filter and its read take both units: declined only once the read left running has let its unit go.
        var declined = false;
        for (var deadline = DateTime.UtcNow.AddSeconds(10); !declined && DateTime.UtcNow < deadline;)
        {
            declined = (await PostAsync(http, "tenant-has-notes")).Kept == 0;
        }

        Assert.Equal((HttpStatusCode.OK, 1), (left.Status, left.Kept));
        Assert.True(declined);
    }

    [Fact]
    public async Task A_body_that_doesnt_read_as_the_record_is_kept_and_rejected_as_today()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, _, key) = Connect();

        using var answered = await http.SendAsync(Signed(connection, key, "[1, 2, 3]", "evt_unreadable_filtered"), Ct);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal($"rejected|{LeveeErrors.InboundUnreadable}", await SettledAsync("evt_unreadable_filtered"));
    }

    [Fact]
    public async Task A_filter_reads_through_the_connection_in_its_scope_and_its_binding_and_headers_from_the_arrival()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();

        // A new tenant holds no notes, so its lookup declines; one bound where the payload says is declined by the arrival alone.
        var empty = await PostAsync(http, "tenant-has-notes");
        var elsewhere = await PostAsync(http, "bound", with: r => r.Headers.Add("x-account", "elsewhere"));
        var mine = await PostAsync(http, "bound", with: r => r.Headers.Add("x-account", "mine"));

        Assert.Equal((HttpStatusCode.OK, 0), (empty.Status, empty.Kept));
        Assert.Equal((HttpStatusCode.OK, 0), (elsewhere.Status, elsewhere.Kept));
        Assert.Equal((HttpStatusCode.OK, 1, "processed"), (mine.Status, mine.Kept, mine.Settled));
    }

    [Fact]
    public async Task Filters_that_block_past_the_bound_still_have_every_delivery_kept_promptly()
    {
        await using var app = await StartAsync(timeout: TimeSpan.FromMilliseconds(100), atOnce: 2);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var id in ids)
        {
            ScreenedNoteSource.Gates[id.ToString()] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Every one answered while the two that took the bound still block: their gates open only after.
        var answers = await Task.WhenAll(ids.Select(async id =>
        {
            using var answered = await http.SendAsync(Signed(connection, key, Note(id, tenant, "block"), $"evt_bound_{id:N}"), Ct);
            return answered.StatusCode;
        }));
        // Past the bound, no filter ran for them at all: the blocked two still hold their units.
        var asked = ids.Count(id => ScreenedNoteSource.Asked.ContainsKey(id.ToString()));
        foreach (var id in ids)
        {
            ScreenedNoteSource.Gates[id.ToString()].SetResult();
        }

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a));
        Assert.Equal(2, asked);
        foreach (var id in ids)
        {
            Assert.Equal("processed", await SettledAsync($"evt_bound_{id:N}"));
        }
    }

    [Fact]
    public async Task A_lookup_that_throws_with_the_payload_logs_its_type_alone()
    {
        var logs = new Logs();
        await using var app = await StartAsync(logs);
        using var http = app.GetTestClient();
        var sentinel = $"+1555{Random.Shared.Next(1_000_000, 9_999_999)}";

        var (status, kept, _, _) = await PostAsync(http, "nested-throw", sentinel);

        Assert.Equal((HttpStatusCode.OK, 1), (status, kept));
        Assert.Contains(logs.Entries, e => e.Message.Contains($"{Source}'s filter didn't decide (read_failed", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, e => e.Message.Contains(sentinel, StringComparison.Ordinal) || e.Exception?.ToString().Contains(sentinel, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Declines_and_what_was_kept_unfiltered_are_counted_by_source()
    {
        using var traced = new Traced();
        using var root = Traced.Root();
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        void InTrace(HttpRequestMessage request) => request.Headers.Add("traceparent", $"00-{root.TraceId}-{root.SpanId}-01");

        await PostAsync(http, "decline", with: InTrace);
        await PostAsync(http, "throw", with: InTrace);
        await PostAsync(http, "failed-read-true", with: InTrace);

        // As the webhook answered each: the kept ones' processing, in their jobs' traces, may count there too.
        Assert.Equal(["declined", "accepted", "accepted"], traced.MeasuredIn(root.TraceId, "levee.inbound.deliveries")
            .Where(m => (string?)m.Tags["levee.inbound.source"] == Source).Select(m => (string?)m.Tags["levee.inbound.outcome"]).Where(o => o != "processed"));
        Assert.Equal(["threw", "read_failed"], traced.MeasuredIn(root.TraceId, "levee.inbound.unfiltered").Select(m => (string?)m.Tags["levee.inbound.reason"]));
    }

    [Fact]
    public void A_source_that_filters_and_takes_no_webhook_is_refused_as_it_registers()
    {
        var services = new ServiceCollection();

        var refused = Assert.Throws<ArgumentException>(() => services.AddLeveeInbound<PolledScreenedNotes, ScreenedNote>("polled-screened", o =>
        {
            o.PollFrom<Sample.Domain.Note>(where: null);
            o.PolledBy<ScreenedNotesPoll>(TimeSpan.FromMinutes(1));
        }));

        Assert.StartsWith(InboundChecks.FilterUnwebhooked.Format("polled-screened", nameof(PolledScreenedNotes)), refused.Message, StringComparison.Ordinal);
    }

    private sealed class PolledScreenedNotes : IInboundHook<ScreenedNote>, IInboundFilter<ScreenedNote>
    {
        public Task<Result<Unit>> DeliverAsync(ScreenedNote record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);

        public Task<bool> KeepsAsync(ScreenedNote record, InboundArrival arrival, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class ScreenedNotesPoll : IInboundPoll<ScreenedNote>
    {
        public Task<Result<InboundPage<ScreenedNote>>> PollAsync(InboundPoll poll, CancellationToken ct) =>
            Task.FromResult<Result<InboundPage<ScreenedNote>>>(new InboundPage<ScreenedNote>([], null));
    }
}
