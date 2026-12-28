using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.AspNetCore;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Inbound;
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
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A mail vendor whose every send Development captures, beside the webhooks: its key is its own record's, never set here.</summary>
[Levee.Http.Provider("inbound_mail", Dev = Levee.Http.DevUses.StandIn)]
internal sealed class InboundMailApi(Levee.Http.ProviderClient<InboundMailApi> mail)
{
    [Levee.Http.ProviderAction("messages.send", Levee.Http.Acts.ByKey), Levee.Http.Delivers(Levee.Http.DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(InboundNote note, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(Levee.Http.ProviderRequest.Post("messages", note).WithIdempotencyKey(key), ct);
}

[Settings("InboundMail", KeyOf = typeof(InboundMailApi))]
internal sealed partial record InboundMailKey([property: Secret] string Key);

/// <summary>A vendor's note, as its webhook posts it: which note, for which tenant, and what a test asks of its processing.</summary>
public sealed record InboundNote(string Id, string Tenant, string Text, string? Fail = null);

/// <summary>A Standard Webhooks source whose delivery writes a note, as the connection, in the step "note".</summary>
internal sealed class NoteSource(Dispatcher dispatcher) : IInboundSource<InboundNote>
{
    private static readonly SystemPrincipal Recorder = new("recorder");

    public static readonly ConcurrentDictionary<Guid, int> Ran = new();

    /// <summary>Notes whose "always" failure has passed: what a fix deployed before a replay does.</summary>
    public static readonly ConcurrentDictionary<Guid, bool> Healed = new();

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
            "always" when !Healed.ContainsKey(id) => Error.Unavailable("probe.down", "The probe's dependency is down."),
            // Text names where: another tenant to enqueue a note into, or the id of a note a recorder writes as the system.
            "enqueue-elsewhere" => Ended(await send.WriteAsync("enqueue", new EnqueueNoteElsewhere(note.Tenant, note.Text, Guid.Parse(note.Id)), ct)),
            // Text is "<tenant>|<note>": a job, enqueued in the delivery's tenant, that writes that note into that tenant as it runs.
            "enqueue-relay" => Ended(await send.WriteAsync("relay", new EnqueueRelay(note.Tenant, note.Text.Split('|')[0], Guid.Parse(note.Text.Split('|')[1])), ct)),
            "enqueue-relay-or-mark" => Ended(await send.WriteAsync("relay", new EnqueueRelay(note.Tenant, note.Text.Split('|')[0], Guid.Parse(note.Text.Split('|')[1]),
                Discards: true), ct)),
            "nested-as-system" => Ended(await send.WriteAsync("nested", new WriteNoteAsRecorder(note.Tenant, Guid.Parse(note.Text)), ct)),
            "watch-as-system" => Ended(await send.WriteAsync("watch", new WatchNotesAsRecorder(note.Tenant), ct)),
            // What a Composition service the hook calls does when it sends as its own: the system, outside any handler.
            "hook-as-system" => Ended(await dispatcher.SendAsync(new CreateNote(Guid.Parse(note.Text), note.Tenant, "as the recorder"), Recorder, ct)),
            // A stream's item counts notes in the tenant the text names, as the delivery's caller or another member of its tenant.
            "stream-caller" => Ended(await send.WriteAsync("stream", new ReadCountedNotes(note.Tenant, "caller", note.Text), ct)),
            "stream-another" => Ended(await send.WriteAsync("stream", new ReadCountedNotes(note.Tenant, "another", note.Text), ct)),
            _ => Unit.Value,
        };
    }

    private static Result<Unit> Ended<T>(Result<T> sent) => sent.IsSuccess ? Unit.Value : sent.Error;
}

/// <summary>A source whose vendor signs with a private key: no scheme dev signs a replay with is one its verifier accepts.</summary>
internal sealed class PrivateKeyNoteSource : IInboundSource<InboundNote>
{
    public string? EventId(InboundEnvelope envelope) => envelope.Header("webhook-id");

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => false;

    public Task<Result<Unit>> DeliverAsync(InboundNote note, InboundDelivery delivery, InboundSender send, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>The same note, its <c>Fail</c> nullable with no default: a payload that leaves it out doesn't read.</summary>
public sealed record StrictNote(string Id, string Tenant, string Text, string? Fail);

/// <summary>A Standard Webhooks source whose record holds a member nullable without saying it may be left out.</summary>
internal sealed class StrictNoteSource : IInboundSource<StrictNote>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(StrictNote note, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var created = await send.WriteAsync("note", new CreateNote(Guid.Parse(note.Id), note.Tenant, note.Text), ct);
        return created.IsSuccess ? Unit.Value : created.Error;
    }
}

/// <summary>Enqueues a note into another tenant: what a caller the policy lets anywhere may try from a delivery bound to one.</summary>
[Operation("probe.inbound_enqueue_elsewhere", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueueNoteElsewhere(string Tenant, string Elsewhere, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueNoteElsewhereHandler(IJobs jobs) : IOperationHandler<EnqueueNoteElsewhere, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueNoteElsewhere operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(new CreateNote(Guid.CreateVersion7(), operation.Elsewhere, $"queued from {operation.Note}"), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>Enqueues, in the delivery's own tenant, a job that writes a note wherever its input says: held as it's enqueued, and as it runs.</summary>
[Operation("probe.inbound_enqueue_relay", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EnqueueRelay(string Tenant, string Target, Guid Note, bool Discards = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class EnqueueRelayHandler(IJobs jobs) : IOperationHandler<EnqueueRelay, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EnqueueRelay operation, OperationContext context, CancellationToken ct)
    {
        var queued = await jobs.EnqueueAsync(operation.Discards
            ? new RelayNoteOrMark(operation.Tenant, operation.Target, operation.Note)
            : new RelayNote(operation.Tenant, operation.Target, operation.Note), new JobOptions { MaxAttempts = 1 }, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}

/// <summary>As <see cref="RelayNote"/>, its end recorded by a discard that counts the notes where it meant to write.</summary>
[Operation("probe.inbound_relay_or_mark", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RelayNoteOrMark(string Tenant, string Target, Guid Note) : IOperation<Unit>, IScopedOperation, IDiscardedAs<MarkRelayFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    public MarkRelayFailed Discarded(JobDiscarded discarded) => new(Tenant, Target, Note, discarded.ErrorCode);
}

internal sealed class RelayNoteOrMarkHandler(Dispatcher dispatcher) : IOperationHandler<RelayNoteOrMark, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RelayNoteOrMark operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new CreateNote(operation.Note, operation.Target, "relayed"), context.Principal, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error;
    }
}

/// <summary>A relay's end: its code, and how a count of the notes where it meant to write ended, kept in <see cref="Marked"/>.</summary>
[Operation("probe.inbound_relay_failed", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)]
public sealed record MarkRelayFailed(string Tenant, string Target, Guid Note, string Code) : IOperation<Unit>, IScopedOperation
{
    public static readonly ConcurrentDictionary<Guid, string> Marked = new();

    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class MarkRelayFailedHandler(Dispatcher dispatcher) : IOperationHandler<MarkRelayFailed, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MarkRelayFailed operation, OperationContext context, CancellationToken ct)
    {
        var counted = await dispatcher.SendAsync(new CountNotes(operation.Target), context.Principal, ct);
        MarkRelayFailed.Marked[operation.Note] = $"{operation.Code}|{(counted.IsSuccess ? "counted" : counted.Error.Code)}";
        return Unit.Value;
    }
}

/// <summary>A job in its tenant whose handler writes a note into <c>Target</c>, as the job's caller.</summary>
[Operation("probe.inbound_relay", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RelayNote(string Tenant, string Target, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RelayNoteHandler(Dispatcher dispatcher) : IOperationHandler<RelayNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RelayNote operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new CreateNote(operation.Note, operation.Target, "relayed"), context.Principal, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error;
    }
}

/// <summary>Writes a note as a recorder of its own, the system: a send that commits on its own, outside the delivery's holds.</summary>
[Operation("probe.inbound_nested_as_system", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WriteNoteAsRecorder(string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteNoteAsRecorderHandler(Dispatcher dispatcher) : IOperationHandler<WriteNoteAsRecorder, Unit>
{
    private static readonly SystemPrincipal Recorder = new("recorder");

    public async Task<Result<Unit>> HandleAsync(WriteNoteAsRecorder operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new CreateNote(operation.Note, operation.Tenant, "as the recorder"), Recorder, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error;
    }
}

/// <summary>Opens a tenant's stream as a recorder of its own, the system: a caller other than the delivery's, as a send would be.</summary>
[Operation("probe.inbound_watch_as_system", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WatchNotesAsRecorder(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WatchNotesAsRecorderHandler(Dispatcher dispatcher) : IOperationHandler<WatchNotesAsRecorder, Unit>
{
    private static readonly SystemPrincipal Recorder = new("recorder");

    public async Task<Result<Unit>> HandleAsync(WatchNotesAsRecorder operation, OperationContext context, CancellationToken ct)
    {
        var opened = await dispatcher.SubscribeAsync(new WatchNotes(operation.Tenant), Recorder, ct);
        return opened.IsSuccess ? Unit.Value : opened.Error;
    }
}

/// <summary>Reads a stream, as the delivery's caller, whose item counts notes in <c>Where</c> as <c>As</c>: what it answered is kept in <see cref="Counted"/>.</summary>
[Operation("probe.inbound_read_stream", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReadCountedNotes(string Tenant, string As, string Where) : IOperation<Unit>, IScopedOperation
{
    public static readonly ConcurrentDictionary<string, string> Counted = new();

    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadCountedNotesHandler(Dispatcher dispatcher) : IOperationHandler<ReadCountedNotes, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReadCountedNotes operation, OperationContext context, CancellationToken ct)
    {
        var opened = await dispatcher.SubscribeAsync(new CountNotesAs(operation.Tenant, operation.As, operation.Where), context.Principal, ct);
        if (!opened.IsSuccess)
        {
            return opened.Error;
        }
        await foreach (var answered in opened.Value.WithCancellation(ct))
        {
            ReadCountedNotes.Counted[operation.Tenant] = answered;
        }
        return Unit.Value;
    }
}

/// <summary>One item: notes counted in <c>Where</c> as the stream's caller, or as another member of its tenant; "ok" or the refusal's code.</summary>
[Operation("probe.inbound_count_as", "member")]
public sealed record CountNotesAs(string Tenant, string As, string Where) : ISubscription<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CountNotesAsHandler(Dispatcher dispatcher) : ISubscriptionHandler<CountNotesAs, string>
{
    public async IAsyncEnumerable<string> SubscribeAsync(CountNotesAs subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var principal = subscription.As == "caller" ? context.Principal : new Member($"another@{subscription.Tenant}", subscription.Tenant);
        var counted = await dispatcher.SendAsync(new CountNotes(subscription.Where), principal, ct);
        yield return counted.IsSuccess ? "ok" : counted.Error.Code;
    }
}

public sealed record SeenDelivery(Guid Id, string EventId, string State, string? Code, int Attempts, bool Replayable);

public sealed record InboundSeen(IReadOnlyList<SeenDelivery> Deliveries);

/// <summary>A tenant's notes' deliveries, as its member reads them.</summary>
[Operation("probe.inbound_list", "member")]
public sealed record ListInboundNotes(string Tenant) : IOperation<InboundSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ListInboundNotesHandler(IInboundDeliveries deliveries) : IOperationHandler<ListInboundNotes, InboundSeen>
{
    public async Task<Result<InboundSeen>> HandleAsync(ListInboundNotes operation, OperationContext context, CancellationToken ct) =>
        new InboundSeen([.. (await deliveries.ListAsync("notes", DateTimeOffset.UnixEpoch, 100, ct))
            .Select(d => new SeenDelivery(d.Id, d.EventId, d.State.ToString(), d.Code, d.Attempts, d.Replayable))]);
}

/// <summary>One of a tenant's notes' deliveries, processed again; <c>Read</c> replays it from a read, which is refused.</summary>
[Operation("probe.inbound_replay", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayInboundNote(string Tenant, Guid Delivery) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReplayInboundNoteHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayInboundNote, string>
{
    public async Task<Result<string>> HandleAsync(ReplayInboundNote operation, OperationContext context, CancellationToken ct) =>
        (await deliveries.ReplayAsync(operation.Delivery, ct)).ToString();
}

[Operation("probe.inbound_replay_read", "member")]
public sealed record ReplayInboundNoteFromRead(string Tenant, Guid Delivery) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReplayInboundNoteFromReadHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayInboundNoteFromRead, string>
{
    public async Task<Result<string>> HandleAsync(ReplayInboundNoteFromRead operation, OperationContext context, CancellationToken ct) =>
        (await deliveries.ReplayAsync(operation.Delivery, ct)).ToString();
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

    private const string DevToken = "run-token";

    /// <param name="dev">Handed dev's collector, as <c>dotnet levee dev</c> hands a Host it runs in Development, with a private-key vendor's route too.</param>
    /// <param name="capturedMail">A Development Host composing a mail provider whose sends it captures, its key unset.</param>
    /// <param name="poll">How seldom Oxbow polls the queue, so a job reaches its worker sooner only by its queue's wake.</param>
    private async Task<WebApplication> StartAsync(bool works = true, int maxAttempts = 3, string queue = "default", bool connectFails = false, Logs? logs = null,
        bool dev = false, bool capturedMail = false, TimeSpan? poll = null)
    {
        var builder = WebApplication.CreateBuilder(capturedMail ? new WebApplicationOptions { EnvironmentName = "Development" } : new WebApplicationOptions());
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
        // One key ring for every Host, as a deployment's replicas share one.
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-tests");
        builder.Services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                    o.Queues["held"] = new QueueOptions { MaxWorkers = 4 };
                    o.Queues[queue] = new QueueOptions { MaxWorkers = 4 };
                }
                o.FetchPollInterval = poll ?? o.FetchPollInterval;
            })
            .AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        ValueTask<InboundConnection?> Connected(IServiceProvider _, string connection, CancellationToken __) => connectFails
            ? throw new InvalidOperationException("The connections' store is down.")
            : ValueTask.FromResult(_connections.TryGetValue(connection, out var c)
                // A connection whose id begins "sys" runs as the system, whom the policy lets anywhere: held all the same.
                ? new InboundConnection(connection.StartsWith("sys", StringComparison.Ordinal) ? new SystemPrincipal(connection) : new Member($"{connection}@{c.Tenant}", c.Tenant),
                    InboundBinding.InScope(c.Namespace, c.Tenant), new InboundMaterial(c.Key))
                : null);
        builder.Services.AddLeveeInbound<NoteSource, InboundNote>("notes", o =>
        {
            o.MaxAttempts = maxAttempts;
            o.Queue = queue;
            o.Connect = Connected;
        });
        builder.Services.AddLeveeInbound<StrictNoteSource, StrictNote>("strict-notes", o => o.Connect = Connected);
        if (capturedMail)
        {
            // Development validates every registration as it builds, and this project registers handlers of other tests' own.
            builder.Host.UseServiceProviderFactory(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false }));
            Levee.Http.LeveeProviderServiceCollectionExtensions.AddLeveeKey(
                Levee.Http.LeveeProviderServiceCollectionExtensions.AddLeveeProvider<InboundMailApi>(builder.Services, http => http.BaseAddress = new Uri("https://mail.inbound.test/")),
                Levee.Http.ProviderKey.Bearer<InboundMailKey>(key => key.Key));
            Levee.Http.LeveeDeliveryServiceCollectionExtensions.AddLeveeDelivery<InboundMailApi, InboundNote>(builder.Services, nameof(InboundMailApi.SendAsync),
                note => new Levee.Http.DevDelivery([note.Tenant]) { Text = note.Text });
        }
        if (dev)
        {
            builder.Services.AddSingleton(new DevHandoff(new Uri("http://127.0.0.1:9/"), DevToken));
            builder.Services.AddLeveeInbound<PrivateKeyNoteSource, InboundNote>("private-key-notes", o => o.Connect = Connected);
        }
        var app = builder.Build();
        app.MapLeveeWebhook<NoteSource>("/webhooks/notes/{connection}");
        app.MapLeveeWebhook<StrictNoteSource>("/webhooks/strict-notes/{connection}");
        if (dev)
        {
            app.MapLeveeWebhook<PrivateKeyNoteSource>("/webhooks/private-key-notes/{connection}");
        }
        await app.StartAsync(Ct);
        return app;
    }

    private (string Connection, string Tenant, byte[] Key) Connect(string? tenant = null, bool system = false)
    {
        var connection = $"{(system ? "sys" : "c")}{Guid.NewGuid():N}";
        tenant ??= $"t{Guid.CreateVersion7():N}";
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);
        _connections[connection] = (tenant, $"{connection}:1", key);
        return (connection, tenant, key);
    }

    // As a Standard Webhooks vendor signs it: what an app's own test of its source posts.
    private static HttpRequestMessage Signed(string connection, byte[] key, string body, string? eventId = null, long? at = null) =>
        Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/notes/{connection}", key, body, eventId, at is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null);

    // As dev's collector replays a payload for the route to sign: unsigned, carrying only the run's mark over it.
    private static HttpRequestMessage Replay(string path, string body)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add(DevReplay.Header, DevReplay.Mark(DevToken, DateTimeOffset.UtcNow, DevReplay.Nonce(), "localhost", path, fixture: false, bytes, []));
        return request;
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

    /// <summary>
    /// Its queue polled once a minute: a delivery is processed within moments only because its job's insert wakes the queue.
    /// How long it took is written out, never asserted, so a loaded machine can't fail it.
    /// </summary>
    [Fact]
    public async Task A_deliverys_job_starts_as_its_delivery_commits_not_at_the_queues_next_poll()
    {
        await using var app = await StartAsync(queue: "prompt", poll: TimeSpan.FromMinutes(1));
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        // Past the producer's first fetch as it starts, which would find the job by itself.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        var answered = await http.SendAsync(Signed(connection, key, Note(id, tenant), "evt_prompt"), Ct);
        var sent = DateTime.UtcNow;
        var deadline = sent.AddSeconds(20);
        while (await NotesAsync(id) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal(1, await NotesAsync(id));
        TestContext.Current.TestOutputHelper?.WriteLine($"answered to processed: {(DateTime.UtcNow - sent).TotalMilliseconds:F0} ms");
    }

    [Fact]
    public async Task A_replay_dev_marks_is_signed_with_its_routes_connection_and_verified_by_its_source_and_one_no_scheme_verifies_is_refused()
    {
        await using var app = await StartAsync(dev: true);
        using var http = app.GetTestClient();
        var (connection, tenant, _) = Connect();
        var id = Guid.CreateVersion7();

        using var replayed = await http.SendAsync(Replay($"/webhooks/notes/{connection}", Note(id, tenant)), Ct);
        using var unsignable = await http.SendAsync(Replay($"/webhooks/private-key-notes/{connection}", Note(Guid.CreateVersion7(), tenant)), Ct);
        using var nowhere = await http.SendAsync(Replay("/webhooks/notes/nobody", Note(Guid.CreateVersion7(), tenant)), Ct);

        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal("Standard Webhooks", replayed.Headers.GetValues(DevReplay.SignedAnswer).Single());
        Assert.Equal("1", await Eventually(async () => await NotesAsync(id) == 1 ? "1" : ""));
        Assert.Equal($"{connection}@{tenant}", await postgres.TextAsync("select subject from levee_audit where operation = 'notes.create' and input ->> 'id' = $1", id.ToString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsignable.StatusCode);
        Assert.Contains("verifier accepts none of the schemes dotnet levee dev inbound signs with", await unsignable.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nowhere.StatusCode);
        Assert.Contains("has the keys its webhook is verified with", await nowhere.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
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
    public async Task A_Host_capturing_a_providers_sends_starts_without_its_key_and_still_refuses_a_delivery_its_connection_didnt_sign()
    {
        await using var app = await StartAsync(capturedMail: true);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();

        using var unsigned = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/notes/{connection}") { Content = new StringContent(Note(id, tenant), Encoding.UTF8, "application/json") };
        var refused = await http.SendAsync(unsigned, Ct);
        var forged = await http.SendAsync(Signed(connection, System.Security.Cryptography.RandomNumberGenerator.GetBytes(24), Note(id, tenant), "evt_captured_forged"), Ct);
        var signed = await http.SendAsync(Signed(connection, key, Note(id, tenant), "evt_captured_signed"), Ct);

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.OK), (refused.StatusCode, forged.StatusCode, signed.StatusCode));
        Assert.Equal("processed", await SettledAsync("evt_captured_signed"));
        Assert.Equal("0", await postgres.TextAsync("select count(*)::text from levee_inbound where event_key = 'evt_captured_forged'"));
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
    public async Task A_tenant_sees_its_own_deliveries_and_replays_a_failed_one_where_it_was_with_a_new_budget()
    {
        await using var app = await StartAsync(maxAttempts: 2);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var stranger = new Member($"eve@{Guid.CreateVersion7():N}", $"t{Guid.CreateVersion7():N}");
        var member = new Member($"ada@{tenant}", tenant);
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var id = Guid.CreateVersion7();
        await http.SendAsync(Signed(connection, key, Note(id, tenant, fail: "always"), "evt_replayed"), Ct);
        Assert.Equal($"failed|{LeveeErrors.InboundAttemptsSpent}", await SettledAsync("evt_replayed"));

        var seen = Assert.Single((await dispatcher.SendAsync(new ListInboundNotes(tenant), member, Ct)).Value.Deliveries);
        var unseen = (await dispatcher.SendAsync(new ListInboundNotes(stranger.Tenant), stranger, Ct)).Value.Deliveries;
        var elsewhere = await dispatcher.SendAsync(new ReplayInboundNote(stranger.Tenant, seen.Id), stranger, Ct);
        var fromRead = await dispatcher.SendAsync(new ReplayInboundNoteFromRead(tenant, seen.Id), member, Ct);
        NoteSource.Healed[id] = true;
        var replayed = await dispatcher.SendAsync(new ReplayInboundNote(tenant, seen.Id), member, Ct);

        Assert.Equal(("evt_replayed", InboundState.Failed, LeveeErrors.InboundAttemptsSpent, 2, true), (seen.EventId, Enum.Parse<InboundState>(seen.State), seen.Code, seen.Attempts, seen.Replayable));
        Assert.Empty(unseen);
        Assert.Equal(nameof(InboundReplay.NotFound), elsewhere.Value);
        Assert.Equal(LeveeErrors.Internal, fromRead.Error?.Code);
        Assert.Equal(nameof(InboundReplay.Replayed), replayed.Value);
        Assert.Equal("processed", await SettledAsync("evt_replayed"));
        // Its write was kept from the first attempt: replayed, it's answered what it committed, and the note is written once.
        Assert.Equal(1, await NotesAsync(id));
        Assert.Equal(3, NoteSource.Ran[id]);
        Assert.Equal(nameof(InboundReplay.Processed), (await dispatcher.SendAsync(new ReplayInboundNote(tenant, seen.Id), member, Ct)).Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(50)]
    public async Task A_vendor_whose_answer_was_lost_sends_again_and_the_event_lands_once(int abortAfterMs)
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var body = Note(id, tenant);
        var eventId = $"evt_lost_{abortAfterMs}";

        // The vendor gives up on its first send at some point: before it's kept, while it's kept, or after, its answer lost.
        using (var abort = new CancellationTokenSource(TimeSpan.FromMilliseconds(abortAfterMs)))
        {
            await Record.ExceptionAsync(() => http.SendAsync(Signed(connection, key, body, eventId), abort.Token));
        }
        var again = await http.SendAsync(Signed(connection, key, body, eventId), Ct);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("processed", await SettledAsync(eventId));
        Assert.Equal("1", await postgres.TextAsync("select count(*)::text from levee_inbound where event_key = $1", eventId));
        Assert.Equal(1, await NotesAsync(id));
    }

    [Fact]
    public async Task A_delivery_whose_caller_may_act_anywhere_writes_and_enqueues_only_where_it_was_accepted()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect(system: true);
        var elsewhere = $"t{Guid.CreateVersion7():N}";
        var direct = Guid.CreateVersion7();
        var queued = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(direct, elsewhere), "evt_system_direct"), Ct);
        await http.SendAsync(Signed(connection, key, Note(queued, tenant, text: elsewhere, fail: "enqueue-elsewhere"), "evt_system_enqueue"), Ct);

        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync("evt_system_direct"));
        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync("evt_system_enqueue"));
        Assert.Equal(0, await NotesAsync(direct));
        Assert.Equal("0", await postgres.TextAsync("select count(*)::text from oxbow_job where args ->> 'Operation' = 'notes.create' and args -> 'Input' ->> 'tenant' = $1", elsewhere));
    }

    /// <summary>
    /// A job a delivery enqueued in its own tenant runs later as its caller restored, whom the policy lets anywhere: held all the
    /// same where the delivery was accepted, so what it writes into the tenant the payload names is refused as it runs.
    /// </summary>
    [Fact]
    public async Task A_job_a_delivery_enqueues_is_held_where_the_delivery_was_accepted_as_it_runs()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect(system: true);
        var elsewhere = $"t{Guid.CreateVersion7():N}";
        var (home, away) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: $"{tenant}|{home}", fail: "enqueue-relay"), "evt_relay_home"), Ct);
        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: $"{elsewhere}|{away}", fail: "enqueue-relay"), "evt_relay_away"), Ct);

        Assert.Equal("processed", await SettledAsync("evt_relay_home"));
        Assert.Equal("processed", await SettledAsync("evt_relay_away"));
        Assert.Equal("completed", await RelayedAsync(home));
        Assert.Equal("cancelled", await RelayedAsync(away));
        Assert.Equal(1, await NotesAsync(home));
        Assert.Equal(0, await NotesAsync(away));
        Assert.Contains(LeveeErrors.ScopeViolation, await postgres.TextAsync("select errors::text from oxbow_job where kind like 'levee_operation%' and args::text like $1",
            $"%{away}%"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A delivery's job whose operation declares a discard runs through its end's own path, held as the delivery was; its discard
    /// is too, and its end keeps the delivery's binding, so a discard settled later from that row alone is held the same.
    /// </summary>
    [Fact]
    public async Task A_job_a_delivery_enqueues_and_its_discard_are_held_where_the_delivery_was_accepted()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect(system: true);
        var elsewhere = $"t{Guid.CreateVersion7():N}";
        var away = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: $"{elsewhere}|{away}", fail: "enqueue-relay-or-mark"), "evt_relay_mark"), Ct);

        Assert.Equal("processed", await SettledAsync("evt_relay_mark"));
        Assert.Equal($"{LeveeErrors.ScopeViolation}|{LeveeErrors.ScopeViolation}", await Eventually(() => Task.FromResult(MarkRelayFailed.Marked.GetValueOrDefault(away, ""))));
        Assert.Equal(0, await NotesAsync(away));
        Assert.Equal(tenant, await postgres.TextAsync(
            "select e.bound ->> 'Scope' from levee_job_end e join oxbow_job j on j.id = e.job_id where j.args::text like $1", $"%{away}%"));
    }

    /// <summary>How the relay job carrying <paramref name="note"/> ended, once it has.</summary>
    private Task<string> RelayedAsync(Guid note) => Eventually(() => postgres.TextAsync(
        "select coalesce(max(state::text) filter (where state::text in ('completed', 'cancelled', 'discarded')), '') from oxbow_job where kind like 'levee_operation%' and args::text like $1",
        $"%{note}%"));

    [Fact]
    public async Task A_delivery_that_sends_as_another_caller_is_refused_before_that_send_runs()
    {
        await using var app = await StartAsync(maxAttempts: 1);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var id = Guid.CreateVersion7();
        var recorded = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(id, tenant, text: recorded.ToString(), fail: "nested-as-system"), "evt_nested"), Ct);

        Assert.StartsWith("failed|", await SettledAsync("evt_nested"), StringComparison.Ordinal);
        Assert.Equal(0, await NotesAsync(recorded));
    }

    [Fact]
    public async Task A_delivery_that_opens_a_stream_as_another_caller_is_refused_before_it_opens()
    {
        await using var app = await StartAsync(maxAttempts: 1);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, fail: "watch-as-system"), "evt_watch"), Ct);

        Assert.StartsWith("failed|", await SettledAsync("evt_watch"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delivery_whose_hook_sends_as_another_caller_is_refused_before_that_send_runs()
    {
        using var logs = new Logs();
        await using var app = await StartAsync(maxAttempts: 1, logs: logs);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var recorded = Guid.CreateVersion7();

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: recorded.ToString(), fail: "hook-as-system"), "evt_hook"), Ct);

        Assert.StartsWith("failed|", await SettledAsync("evt_hook"), StringComparison.Ordinal);
        Assert.Equal(0, await NotesAsync(recorded));
        Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
            "NoteSource.DeliverAsync, run for a vendor's delivery, sent notes.create as a SystemPrincipal", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_streams_item_that_sends_as_another_caller_in_the_same_scope_is_refused()
    {
        using var logs = new Logs();
        await using var app = await StartAsync(logs: logs);
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: tenant, fail: "stream-another"), "evt_stream_another"), Ct);

        Assert.Equal("processed", await SettledAsync("evt_stream_another"));
        Assert.Equal(LeveeErrors.Internal, ReadCountedNotes.Counted[tenant]);
        Assert.Contains(logs.Entries, e => e.Exception?.Message.StartsWith(
            "probe.inbound_count_as, run for a vendor's delivery, sent notes.count as a Member", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_streams_item_sent_as_the_deliverys_caller_reads_where_it_was_accepted_and_nowhere_else()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var (elsewhereConnection, elsewhere, elsewhereKey) = Connect();

        await http.SendAsync(Signed(connection, key, Note(Guid.CreateVersion7(), tenant, text: tenant, fail: "stream-caller"), "evt_stream_here"), Ct);
        await http.SendAsync(Signed(elsewhereConnection, elsewhereKey, Note(Guid.CreateVersion7(), elsewhere, text: tenant, fail: "stream-caller"),
            "evt_stream_elsewhere"), Ct);

        Assert.Equal("processed", await SettledAsync("evt_stream_here"));
        Assert.Equal("processed", await SettledAsync("evt_stream_elsewhere"));
        Assert.Equal("ok", ReadCountedNotes.Counted[tenant]);
        Assert.Equal(LeveeErrors.ScopeViolation, ReadCountedNotes.Counted[elsewhere]);
    }

    /// <summary>
    /// A payload that leaves out a member its record holds nullable reads as null only where the member has a default; without
    /// one it's rejected unreadable. Both are answered 2xx, as every kept delivery is: how the delivery ended says which.
    /// </summary>
    [Fact]
    public async Task A_payload_leaving_out_a_nullable_member_reads_only_where_it_has_a_default_and_is_answered_2xx_either_way()
    {
        await using var app = await StartAsync();
        using var http = app.GetTestClient();
        var (connection, tenant, key) = Connect();
        var (strict, defaulted) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        string Lacking(Guid id) => $$"""{"id":"{{id}}","tenant":"{{tenant}}","text":"from the vendor"}""";

        var rejected = await http.SendAsync(Levee.Testing.LeveeStandardWebhook.Delivery($"/webhooks/strict-notes/{connection}", key, Lacking(strict), "evt_lacks_strict"), Ct);

        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal("rejected|inbound.unreadable", await SettledAsync("evt_lacks_strict"));
        Assert.EndsWith("it lacks fail.", await postgres.TextAsync("select reason from levee_inbound where event_key = 'evt_lacks_strict'"));
        Assert.Equal(0, await NotesAsync(strict));

        var processed = await http.SendAsync(Signed(connection, key, Lacking(defaulted), "evt_lacks_default"), Ct);

        Assert.Equal(HttpStatusCode.OK, processed.StatusCode);
        Assert.Equal("processed", await SettledAsync("evt_lacks_default"));
        Assert.Equal(1, await NotesAsync(defaulted));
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
