using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>A vendor that bills each reading it answers, and answers an echo for free.</summary>
[Provider("meter")]
internal sealed class MeterApi(ProviderClient<MeterApi> meter)
{
    [ProviderAction("reading", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<MeterReading>> ReadAsync(string point, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}"), ct);

    [ProviderAction("echo", Acts.Reads)]
    public Task<Result<MeterReading>> EchoAsync(string point, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"echo/{Uri.EscapeDataString(point)}"), ct);
}

internal sealed record MeterReading(string Point, decimal Value);

/// <summary>The meter's wire, faked: each answer in turn, and the send id each request carried.</summary>
internal sealed class MeterWire : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    public ConcurrentQueue<(string Path, string? SendId)> Sent { get; } = new();

    public MeterWire Answers(string point, decimal value) => Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"point":"{{point}}","value":{{value}}}""", Encoding.UTF8, "application/json"),
    }));

    public MeterWire Then(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.Single() : null));
        return _answers.TryDequeue(out var answer) ? answer(cancellationToken) : throw new InvalidOperationException("No answer.");
    }
}

[Operation("probe.meter_read", "member")]
public sealed record ReadMeter(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reads the meter, writes a note, then refuses: the note goes, the billed reading's record stays.</summary>
[Operation("probe.meter_then_refuse", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record ReadMeterThenRefuse(string Tenant, string Point, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_echo", "member")]
public sealed record EchoMeter(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.billed_sends", "member")]
public sealed record ListBilledSends(string Tenant) : IOperation<IReadOnlyList<BilledSendView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record BilledSendView(Guid Id, string Provider, string Action, string Operation, string Subject, string Outcome, int? Status, string? Failure,
    bool MayHaveReached);

internal sealed class ReadMeterHandler(MeterApi meter) : IOperationHandler<ReadMeter, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeter operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ReadMeterThenRefuseHandler(MeterApi meter, INotes notes) : IOperationHandler<ReadMeterThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReadMeterThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        var reading = await meter.ReadAsync(operation.Point, ct);
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From(reading.IsSuccess ? $"read {reading.Value.Value}" : "unread").Value, context.Now));
        return Error.Validation("probe.refused", "No.");
    }
}

internal sealed class EchoMeterHandler(MeterApi meter) : IOperationHandler<EchoMeter, decimal>
{
    public async Task<Result<decimal>> HandleAsync(EchoMeter operation, OperationContext context, CancellationToken ct) =>
        (await meter.EchoAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ListBilledSendsHandler(IBilledSends sends) : IOperationHandler<ListBilledSends, IReadOnlyList<BilledSendView>>
{
    public async Task<Result<IReadOnlyList<BilledSendView>>> HandleAsync(ListBilledSends operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<BilledSendView>>.Success([.. (await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct))
            .Select(s => new BilledSendView(s.Id, s.Provider, s.Action, s.Operation, s.Subject, s.Outcome.ToString(), s.Status, s.Failure, s.MayHaveReached))]);
}

/// <summary>Every billed send recorded by Levee.Http, as the app's own role, whatever its operation and its call came to.</summary>
public sealed class BilledSendTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(string? app = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app ?? postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private Task<string> RowAsync(string tenant) => postgres.TextAsync(
        "select concat_ws('|', provider, action, operation, subject, coalesce(outcome, '-'), coalesce(status::text, '-'), coalesce(failure, '-'), "
        + "coalesce(may_have_reached::text, '-'), coalesce(attempts::text, '-')) from levee_billed_send where scope = $1", tenant);

    [Fact]
    public async Task A_billed_send_is_recorded_under_the_id_the_vendor_was_sent_with_its_answer()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.Equal(2.5m, read.Value);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));
        var (_, sendId) = Assert.Single(_wire.Sent);
        Assert.Equal(sendId, await postgres.TextAsync("select id::text from levee_billed_send where scope = $1", tenant));
    }

    /// <summary>A lookup is a read in the catalog, whatever its vendor bills: the record is Levee's write, in a transaction of its own.</summary>
    [Fact]
    public async Task A_read_only_operation_makes_a_billed_read_and_its_record_commits()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);
        var descriptor = host.Services.GetRequiredService<OperationCatalog>().Find(typeof(ReadMeter))!;

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.True(descriptor.ReadOnly);
        Assert.Equal(Effects.Read, descriptor.Effects);
        Assert.Equal(2.5m, read.Value);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1 and outcome = 'answered'", tenant));
    }

    [Fact]
    public async Task A_billed_send_stays_recorded_when_its_operation_rolls_back()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        var note = Guid.CreateVersion7();
        _wire.Answers("p-1", 2.5m);

        var refused = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeterThenRefuse(tenant, "p-1", note), ada, Ct);

        Assert.Equal("probe.refused", refused.Error?.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where id = $1", note));
        Assert.Equal($"meter|reading|probe.meter_then_refuse|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));
    }

    [Fact]
    public async Task A_billed_send_whose_call_broke_off_mid_wire_is_recorded_as_one_that_may_have_reached_the_vendor()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Then(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded)));

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.Equal(LeveeErrors.ProviderUnavailable, read.Error?.Code);
        Assert.Single(_wire.Sent);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|failed|-|provider.unavailable|true|1", await RowAsync(tenant));
    }

    /// <summary>A crash mid-send: the vendor's answer never comes back, and its record stands, with no outcome.</summary>
    [Fact]
    public async Task A_billed_send_whose_process_stopped_mid_wire_reads_back_as_unknown_and_maybe_reached()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _wire.Then(async ct =>
        {
            await postgres.ExecuteAsync($"revoke execute on function levee_billed_send_end(uuid, text, integer, text, boolean, integer) from app");
            await stopped.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        try
        {
            await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, stopped.Token);
        }
        catch (OperationCanceledException)
        {
            // How the dispatcher answers a caller that went away.
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app");
        }

        var sends = await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct);

        var send = Assert.Single(sends.Value);
        Assert.Equal(("Unknown", true), (send.Outcome, send.MayHaveReached));
    }

    [Fact]
    public async Task Each_tenant_reads_back_its_own_billed_sends_alone()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, grace) = NewTenant();
        _wire.Answers("p-1", 1m).Answers("p-2", 2m);
        await dispatcher.SendAsync(new ReadMeter(acme, "p-1"), ada, Ct);
        await dispatcher.SendAsync(new ReadMeter(globex, "p-2"), grace, Ct);

        var adas = await dispatcher.SendAsync(new ListBilledSends(acme), ada, Ct);
        var graces = await dispatcher.SendAsync(new ListBilledSends(globex), grace, Ct);

        Assert.Equal(ada.Subject, Assert.Single(adas.Value).Subject);
        Assert.Equal(grace.Subject, Assert.Single(graces.Value).Subject);
        Assert.NotEqual(adas.Value[0].Id, graces.Value[0].Id);
    }

    [Fact]
    public async Task An_unbilled_send_isnt_recorded()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var echoed = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EchoMeter(tenant, "p-1"), ada, Ct);

        Assert.True(echoed.IsSuccess, echoed.Error?.Message);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1", tenant));
        Assert.Null(Assert.Single(_wire.Sent).SendId);
    }

    [Fact]
    public async Task The_runtime_role_reads_billed_sends_and_writes_them_only_through_Levees_writers_once()
    {
        foreach (var privilege in new[] { "insert", "update", "delete", "truncate" })
        {
            Assert.Equal("False", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_billed_send', $1)", privilege));
        }
        Assert.Equal("True", await postgres.TextAsync("select has_table_privilege('app', 'public.levee_billed_send', 'select')"));
        // Owned by an ordinary role, as production's are, so row-level security holds the writers too.
        const string objects = "table public.levee_billed_send, function public.levee_billed_send_begin(uuid,text,text,text,text,text), "
            + "function public.levee_billed_send_end(uuid,text,integer,text,boolean,integer)";
        await postgres.ExecuteAsync("create role billed_definer nosuperuser nobypassrls; grant usage on schema public to billed_definer;");
        await postgres.ExecuteAsync(string.Join(" ", objects.Split(", ").Select(o => $"alter {o} owner to billed_definer;")));
        try
        {
            var (tenant, _) = NewTenant();
            var id = Guid.CreateVersion7();
            await using var app = new NpgsqlConnection(postgres.App);
            await app.OpenAsync(Ct);
            await using (var write = new NpgsqlCommand($"""
                begin;
                select set_config('levee.scope', '{tenant}', true);
                select levee_billed_send_begin('{id}', '{tenant}', 'ada', 'probe.meter_read', 'meter', 'reading');
                select levee_billed_send_end('{id}', 'failed', null, 'provider.unavailable', false, 1);
                select levee_billed_send_end('{id}', 'answered', 200, null, true, 1);
                commit;
                """, app))
            {
                await write.ExecuteNonQueryAsync(Ct);
            }
            // A send is closed only from its own scope, and made only in the scope it's sent from.
            var open = Guid.CreateVersion7();
            await using (var opened = new NpgsqlCommand($"""
                begin;
                select set_config('levee.scope', '{tenant}', true);
                select levee_billed_send_begin('{open}', '{tenant}', 'ada', 'probe.meter_read', 'meter', 'reading');
                commit;
                begin;
                select set_config('levee.scope', 'someone-else', true);
                select levee_billed_send_end('{open}', 'answered', 200, null, true, 1);
                commit;
                """, app))
            {
                await opened.ExecuteNonQueryAsync(Ct);
            }
            await using var stray = new NpgsqlCommand($"""
                begin;
                select set_config('levee.scope', '{tenant}', true);
                select levee_billed_send_begin(gen_random_uuid(), 'someone-else', 'ada', 'probe.meter_read', 'meter', 'reading');
                """, app);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => stray.ExecuteNonQueryAsync(Ct))).SqlState);

            Assert.Equal("failed|false", await postgres.TextAsync("select outcome || '|' || may_have_reached from levee_billed_send where id = $1", id));
            Assert.Equal("-", await postgres.TextAsync("select coalesce(outcome, '-') from levee_billed_send where id = $1", open));
        }
        finally
        {
            await postgres.ExecuteAsync(string.Join(" ", objects.Split(", ").Select(o => $"alter {o} owner to current_user;")));
        }
    }
}

/// <summary>A billed vendor's adapter tested alone, outside any operation: Levee.Testing's recorder keeps what the database would.</summary>
public sealed class BilledSendRecorderTests
{
    [Fact]
    public async Task A_billed_send_outside_any_operation_is_recorded_by_the_tests_recorder_with_its_outcome()
    {
        using var wire = new MeterWire();
        wire.Answers("p-1", 2m);
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/")).ConfigurePrimaryHttpMessageHandler(() => wire);
        var billed = services.AddLeveeBilledSendRecorder();
        await using var provider = services.BuildServiceProvider();

        var read = await provider.GetRequiredService<MeterApi>().ReadAsync("p-1", TestContext.Current.CancellationToken);

        Assert.Equal(2m, read.Value.Value);
        var send = Assert.Single(billed.Sends);
        Assert.Equal(("meter", "reading", "(none)", BilledOutcome.Answered, 200, true), (send.Provider, send.Action, send.Operation, send.Outcome, send.Status, send.MayHaveReached));
        Assert.Equal(send.Id.ToString(), Assert.Single(wire.Sent).SendId);
    }

    [Fact]
    public async Task Without_the_recorder_a_billed_send_outside_any_operation_is_refused_unsent()
    {
        using var wire = new MeterWire();
        wire.Answers("p-1", 2m);
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/")).ConfigurePrimaryHttpMessageHandler(() => wire);
        await using var provider = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<MeterApi>().ReadAsync("p-1", TestContext.Current.CancellationToken));

        Assert.Contains("services.AddLeveeBilledSendRecorder()", refused.Message, StringComparison.Ordinal);
        Assert.Empty(wire.Sent);
    }
}

/// <summary>
/// An installation from alpha.5, as its own <c>dotnet levee db schema --jobs</c> and grants made it: a Host that registers a
/// billed action doesn't start until the owner upgrades it (<c>LeveeSchema.Upgrade</c>, then the grants), and one built but
/// never started refuses its first operation, before anything is sent.
/// </summary>
public sealed class BilledSendUpgradeFromAlpha5Tests
{
    [Fact]
    public async Task A_host_with_a_billed_action_doesnt_start_until_the_installation_is_upgraded_then_records()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var container = new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine").Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(container.GetConnectionString());
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.5");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), ct));
        await AsOwner(SampleDbContext.Sql);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), ct));
        var app = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Username = "jobs", Password = "jobs" }.ConnectionString;
        using var wire = new MeterWire();
        wire.Answers("p-1", 1m);
        using var logs = new Logs();
        IHost Build()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.AddProvider(logs);
            builder.Configuration["Sample:BannedWords"] = "list";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs));
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/")).ConfigurePrimaryHttpMessageHandler(() => wire);
            return builder.Build();
        }
        const string refusal = "meter reading is billed, and public's Levee schema has no levee_billed_send or its writers (an installation from before 0.0.1-alpha.5.1)";
        var ada = new Member("ada@acme", "acme");

        using (var starting = Build())
        {
            var refused = await Record.ExceptionAsync(() => starting.StartAsync(ct));
            Assert.Contains(refusal, refused?.ToString() ?? "", StringComparison.Ordinal);
        }
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var before = await dispatcher.SendAsync(new ReadMeter("acme", "p-1"), ada, ct);
        await AsOwner(LeveeSchema.Upgrade());
        await AsOwner(PostgresFixture.Grants);
        var after = await dispatcher.SendAsync(new ReadMeter("acme", "p-1"), ada, ct);

        Assert.Equal(LeveeErrors.Internal, before.Error?.Code);
        Assert.Contains(logs.Entries, e => e.Exception?.Message.Contains(refusal, StringComparison.Ordinal) == true);
        Assert.True(after.IsSuccess, string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString()).OfType<string>()));
        Assert.Equal(1m, after.Value);
        Assert.Single(wire.Sent);
        await using var owner = new NpgsqlConnection(container.GetConnectionString());
        await owner.OpenAsync(ct);
        await using var recorded = new NpgsqlCommand("select count(*) from levee_billed_send where outcome = 'answered'", owner);
        Assert.Equal(1L, await recorded.ExecuteScalarAsync(ct));
    }
}
