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

/// <summary>A change to the platform's own catalog, as its CMS posts it: which entry, and what a test asks of its processing.</summary>
public sealed record CatalogChange(string Id, string Name, string Do);

/// <summary>The platform's CMS: a vendor account no tenant holds, its deliveries processed as the system.</summary>
internal sealed class CatalogSource : IInboundSource<CatalogChange>
{
    /// <summary>How many times each event's hook ran.</summary>
    public static readonly ConcurrentDictionary<string, int> Ran = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(CatalogChange change, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        Ran.AddOrUpdate(delivery.EventId, 1, (_, n) => n + 1);
        switch (change.Do)
        {
            case "publish":
                var published = await send.WriteAsync("publish", new PublishProbePlan(Guid.Parse(change.Id), change.Name), ct);
                if (!published.IsSuccess)
                {
                    return published.Error;
                }
                var counted = await send.ReadAsync(new CountProbePlans(change.Name), ct);
                return counted.IsSuccess ? Unit.Value : counted.Error;
            case "touch-then-die":
                var touched = await send.WriteAsync("touch", new TouchProbeCatalog(Guid.Parse(change.Id)), ct);
                if (!touched.IsSuccess)
                {
                    return touched.Error;
                }
                return delivery.Attempt == 1 ? throw new InvalidOperationException("The worker died after the step committed.") : Unit.Value;
            case "tenant-write":
                return Ended(await send.WriteAsync("tenant", new WriteProbeProjectNote("rocket", change.Name), ct));
            case "tenant-read":
                var read = await send.ReadAsync(new ReadProbeProjectTexts("rocket"), ct);
                return read.IsSuccess ? Unit.Value : read.Error;
            case "tenant-decide":
                var decided = await send.DecideAsync("route", new ReadProbeProjectTexts("rocket"), null, ct);
                return decided.IsSuccess ? Unit.Value : decided.Error;
            // Handed to the project Name names, then a text written into its own key and its live subscope.
            case "hand":
                var handed = await send.HandToAsync(change.Name, ct);
                if (!handed.IsSuccess)
                {
                    return handed.Error;
                }
                var keyed = await send.WriteAsync("key", new WriteHandedText(change.Name, "in the key"), ct);
                return keyed.IsSuccess ? Ended(await send.WriteAsync("live", new WriteHandedText($"{change.Name}:live", "in live"), ct)) : keyed.Error;
            // Handed to rocket, then what Name names tried beyond it.
            case "hand-then":
                var into = await send.HandToAsync("rocket", ct);
                if (!into.IsSuccess)
                {
                    return into.Error;
                }
                return change.Name switch
                {
                    "comet" => Ended(await send.WriteAsync("comet", new WriteHandedText("comet", "elsewhere"), ct)),
                    "publish" => Ended(await send.WriteAsync("publish", new PublishProbePlan(Guid.Parse(change.Id), "after"), ct)),
                    "count" => (await send.ReadAsync(new CountProbePlans("after"), ct)) is { IsSuccess: false } tally ? tally.Error : Unit.Value,
                    "nested" => Ended(await send.WriteAsync("nested", new WriteHandedText("rocket", "outer", Then: "nested:comet"), ct)),
                    "enqueue" or "enqueue-as" or "start" => Ended(await send.WriteAsync("then", new WriteHandedText("rocket", "outer", Then: change.Name), ct)),
                    _ => Unit.Value,
                };
            case "publish-then-hand":
                var first = await send.WriteAsync("publish", new PublishProbePlan(Guid.Parse(change.Id), change.Name), ct);
                return first.IsSuccess ? await send.HandToAsync("rocket", ct) : first.Error;
            // Handed to rocket and written there, the worker dying; the next attempt hands it to comet, and goes on as if it hadn't.
            case "hand-elsewhere-later":
                if (delivery.Attempt == 1)
                {
                    var once = await send.HandToAsync("rocket", ct);
                    var wrote = once.IsSuccess ? await send.WriteAsync("text", new WriteHandedText("rocket", "first"), ct) : once.Error;
                    return wrote.IsSuccess ? throw new InvalidOperationException("The worker died after the step committed.") : wrote.Error;
                }
                _ = await send.HandToAsync("comet", ct);
                return Unit.Value;
            // A process started at the platform's level, which writes where Name says as it runs.
            case "start-run":
                return Ended(await send.WriteAsync("start", new StartProbeRun(change.Id, change.Name), ct));
            case "parent-read":
                var routed = await send.ReadAsync(new RouteProbeText("c1", "rocket"), ct);
                return routed.IsSuccess ? Unit.Value : routed.Error;
            default:
                return Unit.Value;
        }
    }

    private static Result<Unit> Ended(Result<Unit> sent) => sent.IsSuccess ? Unit.Value : sent.Error;
}

/// <summary>Someone who isn't the system, under the platform connection's own name.</summary>
public sealed record CatalogEditor(string Subject) : Principal(Subject);

/// <summary>
/// The system may do anything here, its jobs and processes too, so what holds a platform's delivery is its binding, not the
/// policy.
/// </summary>
[Refuses("access.denied")]
internal sealed class SystemAnywhere : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is SystemPrincipal or JobPrincipal { System: true } ? null : Error.Forbidden("access.denied", "No."));
}

/// <summary>Starts, at the platform's level, a process that writes where <c>Into</c> says: a project's text, or the platform's catalog.</summary>
[Operation("probe.catalog_start_run", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true)]
public sealed record StartProbeRun(string Id, string Into) : IOperation<Unit>;

internal sealed class StartProbeRunHandler(IJobs jobs) : IOperationHandler<StartProbeRun, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StartProbeRun operation, OperationContext context, CancellationToken ct)
    {
        await jobs.StartAsync(new ProbeRun(operation.Id, operation.Into), null, ct);
        return Unit.Value;
    }
}

public sealed record ProbeRun(string Id, string Into);

/// <summary>Writes into a project, or publishes to the catalog, as the system's process: how each send ended, by its run's id.</summary>
internal sealed class ProbeRunProcess(Dispatcher dispatcher) : IProcess<ProbeRun>
{
    private static readonly SystemPrincipal Another = new("another");

    public static readonly ConcurrentDictionary<string, string> Ended = new();

    public async Task RunAsync(ProbeRun input, ProcessContext context, CancellationToken ct)
    {
        var sent = input.Into switch
        {
            "platform" => await context.SendAsync(new PublishProbePlan(Guid.Parse(input.Id), "from a process"), ct),
            // What a Composition service the process calls does when it sends as its own: the platform's work, at its level.
            "as-another" => await dispatcher.SendAsync(new PublishProbePlan(Guid.Parse(input.Id), "as another"), Another, ct),
            _ => await context.SendAsync(new WriteHandedText(input.Into, "from a process"), ct),
        };
        Ended[input.Id] = sent.IsSuccess ? "ok" : sent.Error.Code;
    }
}

/// <summary>The platform's catalog: a table every scope shares, which only the platform writes.</summary>
[Port]
public interface IProbeCatalog
{
    Task PublishAsync(Guid id, string name, CancellationToken ct);

    Task<long> CountAsync(string name, CancellationToken ct);
}

[Adapter]
internal sealed class EfProbeCatalog(ParentWorkDb db) : IProbeCatalog
{
    public Task PublishAsync(Guid id, string name, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into plans (id, name) values ({id}, {name}) on conflict do nothing", ct);

    public Task<long> CountAsync(string name, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"select count(*) as \"Value\" from plans where name = {name}").SingleAsync(ct);
}

/// <summary>A catalog entry published across every scope.</summary>
[Operation("probe.catalog_publish", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true)]
public sealed record PublishProbePlan(Guid Id, string Name) : IOperation<Unit>;

internal sealed class PublishProbePlanHandler(IProbeCatalog catalog) : IOperationHandler<PublishProbePlan, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PublishProbePlan operation, OperationContext context, CancellationToken ct)
    {
        await catalog.PublishAsync(operation.Id, operation.Name, ct);
        return Unit.Value;
    }
}

/// <summary>A text written into the project scope its input names, and what its handler does after, as the delivery's caller.</summary>
[Operation("probe.handed_text", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true, Errors = ["probe.refused"])]
public sealed record WriteHandedText(string Scope, string Body, string Then = "") : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class WriteHandedTextHandler(IParentWorkStore store, Dispatcher dispatcher, IJobs jobs, IPlatformJobs platform) : IOperationHandler<WriteHandedText, Unit>
{
    public async Task<Result<Unit>> HandleAsync(WriteHandedText operation, OperationContext context, CancellationToken ct)
    {
        await store.WriteTextAsync(context.NewId(), context.Scope.Partition!, null, operation.Body, ct);
        if (operation.Then.StartsWith("nested:", StringComparison.Ordinal))
        {
            var nested = await dispatcher.SendAsync(new WriteHandedText(operation.Then["nested:".Length..], "nested"), context.Principal, ct);
            return nested.IsSuccess ? Unit.Value : nested.Error;
        }
        if (operation.Then is "enqueue" or "enqueue-as")
        {
            var queued = operation.Then == "enqueue"
                ? await jobs.EnqueueAsync(new WriteHandedText(operation.Scope, "queued"), null, ct)
                : await platform.EnqueueAsAsync(new SystemPrincipal("another"), new WriteHandedText(operation.Scope, "queued"), null, ct);
            return queued.IsSuccess ? Unit.Value : queued.Error;
        }
        if (operation.Then == "start")
        {
            try
            {
                await jobs.StartAsync(new FencedInput(operation.Scope, "never"), null, ct);
            }
            catch (InvalidOperationException e) when (e.Message.Contains("for a vendor's delivery its hook handed to a partition", StringComparison.Ordinal))
            {
                return Error.Forbidden("probe.refused", e.Message);
            }
        }
        return Unit.Value;
    }
}

public sealed record ProbePlanCount(long Count);

/// <summary>The catalog read in no one's scope: what every scope shares.</summary>
[Operation("probe.catalog_count", "system", Unscoped = true)]
public sealed record CountProbePlans(string Name) : IOperation<ProbePlanCount>;

internal sealed class CountProbePlansHandler(IProbeCatalog catalog) : IOperationHandler<CountProbePlans, ProbePlanCount>
{
    public async Task<Result<ProbePlanCount>> HandleAsync(CountProbePlans operation, OperationContext context, CancellationToken ct) =>
        new ProbePlanCount(await catalog.CountAsync(operation.Name, ct));
}

public sealed record ProbeTouched(int Run);

/// <summary>A write in no one's scope, counting how often its handler ran.</summary>
[Operation("probe.catalog_touch", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Unscoped = true, Internal = true)]
public sealed record TouchProbeCatalog(Guid Id) : IOperation<ProbeTouched>;

internal sealed class TouchProbeCatalogHandler : IOperationHandler<TouchProbeCatalog, ProbeTouched>
{
    public static readonly ConcurrentDictionary<Guid, int> Runs = new();

    public Task<Result<ProbeTouched>> HandleAsync(TouchProbeCatalog operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<ProbeTouched>>(new ProbeTouched(Runs.AddOrUpdate(operation.Id, 1, (_, n) => n + 1)));
}

/// <summary>
/// A vendor account the platform holds, through the inbox, as the app's own role: processed as the system at no tenant's
/// level, its writes held there whatever the policy lets the system do, and refused once its caller isn't the system.
/// </summary>
public sealed class InboundPlatformTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(24);

    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("levee-inbound-platform-keys");

    // Who the platform's connection runs as, as the app keeps it: a test changes it between acceptance and processing.
    private Func<string, Principal> _caller = name => new SystemPrincipal(name);

    public void Dispose() => _keys.Delete(recursive: true);

    private sealed record Database(string Owner, string App, string Jobs);

    private async Task<Database> DatabaseAsync()
    {
        var name = $"inbound_platform_{Guid.CreateVersion7():N}";
        var app = await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await OwnerAsync(owner, $"""
            {OxbowSql.Sql}
            {LeveeSchema.ProcessJobTable()}
            create table projects (id text primary key, organization_id text not null);
            {LeveeSchema.ParentIsolation("projects", "organization_id")}
            {LeveeSchema.ScopeParents("projects", "id", "organization_id")}
            create table plans (id uuid primary key, name text not null);
            {LeveeSchema.Shared("plans")}
            create table texts (id uuid primary key, project text not null, event_id text, body text not null);
            {LeveeSchema.PartitionIsolation("texts", "project")}
            {PostgresFixture.Grants}
            select set_config('levee.platform', 'on', true);
            insert into projects values ('rocket', 'acme');
            """);
        return new(owner, app, new NpgsqlConnectionStringBuilder(postgres.Jobs) { Database = name }.ConnectionString);
    }

    private static async Task<string> OwnerAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        // Row-level security binds the owner too.
        await using (var platform = new NpgsqlCommand("select set_config('levee.platform', 'on', true)", connection, transaction))
        {
            await platform.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var value = (await command.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        await transaction.CommitAsync(Ct);
        return value;
    }

    private async Task<WebApplication> StartAsync(Database db, bool works = true)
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
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_keys).SetApplicationName("levee-inbound-platform-tests");
        builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(db.Jobs), o =>
            {
                if (works)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 4 };
                }
            })
            .AddLeveeJobs().AddArgsEncryption(_ => { });
        builder.Services.AddSingleton<IRetryPolicy, RetrySoon>();
        builder.Services.AddSingleton<IParentWorkHooks>(new ParentWorkHooks());
        builder.Services.AddSingleton<IAccessPolicy, SystemAnywhere>();
        builder.Services.AddLeveeInbound<CatalogSource, CatalogChange>("catalog", o => o.Connect = (_, connection, _) =>
            ValueTask.FromResult<InboundConnection?>(connection == "cms"
                ? new InboundConnection(_caller("cms"), InboundBinding.Platform("cms"), new InboundMaterial(Key))
                : null));
        var app = builder.Build();
        app.MapLeveeWebhook<CatalogSource>("/webhooks/catalog/{connection}");
        await app.StartAsync(Ct);
        return app;
    }

    private static HttpRequestMessage Signed(string eventId, CatalogChange change) =>
        Levee.Testing.LeveeStandardWebhook.Delivery("/webhooks/catalog/cms", Key,
            System.Text.Json.JsonSerializer.Serialize(change, System.Text.Json.JsonSerializerOptions.Web), eventId);

    private static async Task<string> SettledAsync(Database db, string eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var state = await OwnerAsync(db.Owner,
                $"select coalesce(max(case when state <> 'pending' then state || coalesce('|' || code, '') end), '') from levee_inbound where event_key = '{eventId}'");
            if (state != "" || DateTime.UtcNow > deadline)
            {
                return state;
            }
            await Task.Delay(100, Ct);
        }
    }

    private static string Event() => $"evt_{Guid.NewGuid():N}";

    [Fact]
    public async Task A_platforms_delivery_publishes_across_every_scope_and_reads_what_every_scope_shares_as_the_system()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var id = Guid.CreateVersion7();
        var eventId = Event();

        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed(eventId, new CatalogChange(id.ToString(), "gold", "publish")), Ct)).StatusCode);

        Assert.Equal("processed", await SettledAsync(db, eventId));
        Assert.Equal("1", await OwnerAsync(db.Owner, $"select count(*)::text from plans where id = '{id}'"));
        Assert.Equal("cms", await OwnerAsync(db.Owner, "select subject from levee_audit where operation = 'probe.catalog_publish'"));
        Assert.Equal("", await OwnerAsync(db.Owner, "select coalesce(max(bound_scope), '') || coalesce(max(bound_parent), '') from levee_inbound"));
    }

    [Theory]
    [InlineData("tenant-write")]
    [InlineData("tenant-read")]
    [InlineData("tenant-decide")]
    public async Task A_platforms_delivery_reaches_no_tenants_scope_whatever_the_policy_lets_the_system_do(string attempt)
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "into rocket", attempt)), Ct);

        Assert.Equal($"refused|{LeveeErrors.ScopeViolation}", await SettledAsync(db, eventId));
        Assert.Equal("0", await OwnerAsync(db.Owner, "select count(*)::text from texts"));
    }

    [Fact]
    public async Task A_platforms_delivery_reaches_no_parents_level_since_the_system_is_held_to_none()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "x", "parent-read")), Ct);

        Assert.Equal($"refused|{LeveeErrors.CallerUnscoped}", await SettledAsync(db, eventId));
    }

    [Fact]
    public async Task A_step_in_no_ones_scope_that_committed_before_the_worker_died_is_answered_what_it_committed()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var id = Guid.CreateVersion7();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(id.ToString(), "touched", "touch-then-die")), Ct);

        Assert.Equal("processed", await SettledAsync(db, eventId));
        Assert.Equal(2, CatalogSource.Ran[eventId]);
        Assert.Equal(1, TouchProbeCatalogHandler.Runs[id]);
        Assert.Equal("1", await OwnerAsync(db.Owner, $"select count(*)::text from levee_audit where operation = 'probe.catalog_touch' and input ->> 'id' = '{id}'"));
    }

    [Fact]
    public async Task A_platform_connection_whose_caller_isnt_the_system_keeps_nothing()
    {
        var db = await DatabaseAsync();
        _caller = name => new CatalogEditor(name);
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "x", "publish")), Ct));

        Assert.Contains("is bound to the platform, but its caller, a CatalogEditor, isn't the system", thrown.Message, StringComparison.Ordinal);
        Assert.Equal("0", await OwnerAsync(db.Owner, $"select count(*)::text from levee_inbound where event_key = '{eventId}'"));
    }

    [Fact]
    public async Task A_platforms_delivery_whose_connection_runs_as_someone_else_by_the_same_name_by_the_time_its_processed_isnt_processed()
    {
        var db = await DatabaseAsync();
        var eventId = Event();
        await using (var accepting = await StartAsync(db, works: false))
        {
            using var http = accepting.GetTestClient();
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "x", "publish")), Ct)).StatusCode);
            await accepting.StopAsync(Ct);
        }
        _caller = name => new CatalogEditor(name);

        await using var processing = await StartAsync(db);

        Assert.Equal($"refused|{LeveeErrors.InboundBindingChanged}", await SettledAsync(db, eventId));
        Assert.False(CatalogSource.Ran.ContainsKey(eventId));
    }

    /// <summary>
    /// A process a platform's delivery starts runs at the platform's level, which confines it nowhere: held all the same as the
    /// delivery was, so it publishes to the catalog and writes into no project, whatever the policy lets the system's process do.
    /// </summary>
    [Fact]
    public async Task A_process_a_platforms_delivery_starts_reaches_no_tenants_scope_as_it_runs()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var (into, publish) = (Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString());
        var (intoEvent, publishEvent) = (Event(), Event());

        await http.SendAsync(Signed(intoEvent, new CatalogChange(into, "rocket", "start-run")), Ct);
        await http.SendAsync(Signed(publishEvent, new CatalogChange(publish, "platform", "start-run")), Ct);

        Assert.Equal("processed", await SettledAsync(db, intoEvent));
        Assert.Equal("processed", await SettledAsync(db, publishEvent));
        Assert.Equal(LeveeErrors.ScopeViolation, await RanAsync(into));
        Assert.Equal("ok", await RanAsync(publish));
        Assert.Equal("0|1", await OwnerAsync(db.Owner, $"select (select count(*) from texts) || '|' || (select count(*) from plans where id = '{publish}')"));
    }

    /// <summary>A process a delivery starts sends only as its caller: a send as another principal, at its own level, is refused before it runs.</summary>
    [Fact]
    public async Task A_process_a_platforms_delivery_starts_that_sends_as_another_caller_is_refused_before_that_send_runs()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var run = Guid.CreateVersion7().ToString();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(run, "as-another", "start-run")), Ct);

        Assert.Equal("processed", await SettledAsync(db, eventId));
        Assert.Equal(LeveeErrors.Internal, await RanAsync(run));
        Assert.Equal("0", await OwnerAsync(db.Owner, $"select count(*)::text from plans where id = '{run}'"));
    }

    private static async Task<string> RanAsync(string run)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!ProbeRunProcess.Ended.ContainsKey(run) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        return ProbeRunProcess.Ended.GetValueOrDefault(run, "");
    }

    [Fact]
    public async Task A_platforms_delivery_handed_to_a_project_writes_into_its_key_and_its_subscopes_as_the_system()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "rocket", "hand")), Ct);

        Assert.Equal("processed", await SettledAsync(db, eventId));
        Assert.Equal("2", await OwnerAsync(db.Owner, "select count(*)::text from texts where project = 'rocket'"));
        Assert.Equal("cms,cms", await OwnerAsync(db.Owner, "select string_agg(subject, ',') from levee_audit where operation = 'probe.handed_text'"));
        Assert.Equal("rocket", await OwnerAsync(db.Owner, $"select handed_to from levee_inbound where event_key = '{eventId}'"));
    }

    [Theory]
    [InlineData("comet")]
    [InlineData("publish")]
    [InlineData("count")]
    [InlineData("nested")]
    [InlineData("enqueue")]
    [InlineData("enqueue-as")]
    [InlineData("start", "probe.refused")]
    public async Task A_platforms_delivery_handed_to_a_project_reaches_nothing_beyond_it(string beyond, string refused = LeveeErrors.ScopeViolation)
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), beyond, "hand-then")), Ct);

        Assert.Equal($"refused|{refused}", await SettledAsync(db, eventId));
        Assert.Equal("0|0", await OwnerAsync(db.Owner, "select (select count(*) from texts) || '|' || (select count(*) from plans)"));
        Assert.Equal("0", await OwnerAsync(db.Owner, "select count(*)::text from oxbow_job where kind <> 'levee_inbound' and (args::text like '%queued%' or args::text like '%never%')"));
    }

    [Fact]
    public async Task A_platforms_delivery_that_wrote_at_the_platforms_level_is_handed_to_no_project()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "gold", "publish-then-hand")), Ct);

        Assert.Equal($"refused|{LeveeErrors.InboundHandedElsewhere}", await SettledAsync(db, eventId));
        Assert.Equal("1|-", await OwnerAsync(db.Owner, $"select (select count(*) from plans) || '|' || coalesce((select handed_to from levee_inbound where event_key = '{eventId}'), '-')"));
    }

    [Fact]
    public async Task A_later_attempt_hands_a_delivery_to_the_project_an_earlier_one_did_or_it_ends_refused()
    {
        var db = await DatabaseAsync();
        await using var app = await StartAsync(db);
        using var http = app.GetTestClient();
        var eventId = Event();

        await http.SendAsync(Signed(eventId, new CatalogChange(Guid.CreateVersion7().ToString(), "x", "hand-elsewhere-later")), Ct);

        // Refused whatever the hook made of its handoff: its writes are rocket's, and none of comet's follow them.
        Assert.Equal($"refused|{LeveeErrors.InboundHandedElsewhere}", await SettledAsync(db, eventId));
        Assert.Equal(2, CatalogSource.Ran[eventId]);
        Assert.Equal("rocket", await OwnerAsync(db.Owner, "select string_agg(project, ',') from texts"));
    }
}
