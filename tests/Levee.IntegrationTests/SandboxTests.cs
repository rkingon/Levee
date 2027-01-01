extern alias cli;

using cli::Levee.Cli;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Http;
using Levee.Oxbow;
using Levee.Sandbox;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A control's reset and capture in one platform write, refused after them where asked: the reset rolls back with it, the capture stands.</summary>
[Operation("probe.standin_control", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record StandInControl(string Provider, string Person, string Delivery, bool Refuse) : IOperation<Unit>;

internal sealed class StandInControlHandler(IServiceProvider services) : IOperationHandler<StandInControl, Unit>
{
    public async Task<Result<Unit>> HandleAsync(StandInControl operation, OperationContext context, CancellationToken ct)
    {
        var store = services.GetRequiredService<IStandInStore>();
        await store.ResetAsync(operation.Provider, operation.Person, ct);
        await store.CaptureAsync(new CapturedDelivery(SandboxTests.Send(operation.Delivery, "ada@example.com", codeBearing: false), false, null), ct);
        return operation.Refuse ? Error.Validation("probe.refused", "Refused after the reset.") : Unit.Value;
    }
}

/// <summary>A stand-in's keep from a read: made beside the read's transaction, which takes no write.</summary>
[Operation("probe.standin_keep", "member", Platform = true)]
public sealed record StandInKeepInRead(string Provider, string Person, string State) : IOperation<bool>;

internal sealed class StandInKeepInReadHandler(IServiceProvider services) : IOperationHandler<StandInKeepInRead, bool>
{
    public async Task<Result<bool>> HandleAsync(StandInKeepInRead operation, OperationContext context, CancellationToken ct)
    {
        var store = services.GetRequiredService<IStandInStore>();
        var read = await store.StateAsync(operation.Provider, operation.Person, ct);
        return await store.KeepAsync(operation.Provider, operation.Person, operation.State, read.Generation, ct);
    }
}

/// <summary>
/// The sandbox's store in its database, reached as the app's own role, and a stood-in provider's kept answers keyed by its
/// generation in the sandbox and under dev's collector alike.
/// </summary>
public sealed class SandboxTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ValuerWire _wire = new();

    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    internal static DevSend Send(string id, string to, bool codeBearing, DateTimeOffset? at = null, string subject = "Your code") =>
        new(id, DevShapes.NewId(), DevChannel.Email, "mail", "messages.send", [to], subject, "123456", null, at ?? DateTimeOffset.UtcNow, codeBearing);

    /// <summary>
    /// A Host of the suite's in <paramref name="environment"/>, the valuer stood in by <paramref name="answer"/>: under dev's
    /// collector where <paramref name="handoff"/> names it.
    /// </summary>
    private IHost Build(string environment, Func<IServiceProvider, string, Valued>? answer = null, DevHandoff? handoff = null, RecordingCache? shared = null,
        IDataProtectionProvider? ring = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        // The suite's catalog holds handlers other tests compose the services of: Development's validation of every one isn't this test's.
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true }));
        builder.Logging.AddProvider(_logs);
        builder.Configuration["Sample:BannedWords"] = "list";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        builder.Services.AddSingleton(ring ?? new EphemeralDataProtectionProvider());
        if (shared is not null)
        {
            builder.Services.AddSingleton<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(shared);
        }
        if (handoff is not null)
        {
            builder.Services.AddSingleton(handoff);
        }
        builder.Services.AddLeveeProvider<ValuerApi>(http => http.BaseAddress = new Uri("https://valuer.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _wire);
        IServiceProvider? built = null;
        if (answer is not null)
        {
            StandInRegistry.Add<ValuerApi>(builder.Services, typeof(ValuerStandIn), null, (_, _, request) =>
                (StandInAnswer<Valued>)answer(built!, Uri.UnescapeDataString(request.Path["values/".Length..])));
        }
        var host = builder.Build();
        built = host.Services;
        return host;
    }

    private sealed class ValuerStandIn;

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    private IStandInStore Store(IHost host) => host.Services.GetRequiredService<IStandInStore>();

    [Fact]
    public async Task The_runtime_role_reaches_the_stand_ins_tables_through_their_functions_alone()
    {
        await using var app = NpgsqlDataSource.Create(postgres.App);
        foreach (var table in new[] { SandboxSchema.Generation, SandboxSchema.Scenario, SandboxSchema.State, SandboxSchema.Delivery })
        {
            await using var read = app.CreateCommand($"select count(*) from {table}");
            var refused = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        await using var sweep = app.CreateCommand("select levee_standin_sweep()");
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => sweep.ExecuteScalarAsync(Ct))).SqlState);
        await using var generation = app.CreateCommand("select levee_standin_generation('nobody')");
        Assert.Equal(0L, await generation.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task The_sandboxs_store_keeps_a_scenario_a_persons_state_and_a_reset_that_moves_the_generation()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var provider = $"p{Guid.CreateVersion7():N}";

        await store.ChooseAsync(provider, "rate_limited", Ct);
        var before = await store.StateAsync(provider, "ada", Ct);
        Assert.True(await store.KeepAsync(provider, "ada", """{"step":2}""", before.Generation, Ct));
        var kept = await store.StateAsync(provider, "ada", Ct);
        await store.ResetAsync(provider, "ada", Ct);
        var after = await store.StateAsync(provider, "ada", Ct);

        Assert.IsType<PostgresStandInStore>(store);
        Assert.Equal("rate_limited", await store.ScenarioAsync(provider, Ct));
        Assert.Equal("""{"step":2}""", kept.State);
        Assert.Null(after.State);
        Assert.NotEqual(before.Generation, after.Generation);
        Assert.Equal(after.Generation, await store.GenerationAsync(provider, Ct));
        Assert.False(await store.KeepAsync(provider, "ada", "stale", before.Generation, Ct));
        await store.ChooseAsync(provider, null, Ct);
        Assert.Null(await store.ScenarioAsync(provider, Ct));
    }

    [Fact]
    public async Task A_keep_read_before_a_reset_still_uncommitted_waits_for_it_and_is_refused()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var provider = $"p{Guid.CreateVersion7():N}";
        var read = await store.StateAsync(provider, "ada", Ct);

        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using (var tx = await app.BeginTransactionAsync(Ct))
        {
            await using (var reset = new NpgsqlCommand("select levee_standin_reset($1, null)", app, tx) { Parameters = { new() { Value = provider } } })
            {
                await reset.ExecuteScalarAsync(Ct);
            }
            var keep = store.KeepAsync(provider, "ada", "stale", read.Generation, Ct).AsTask();
            await Task.Delay(300, Ct);
            Assert.False(keep.IsCompleted);
            await tx.CommitAsync(Ct);
            Assert.False(await keep);
        }
        Assert.Null((await store.StateAsync(provider, "ada", Ct)).State);
    }

    [Fact]
    public async Task A_control_resets_in_its_operation_and_rolls_back_with_it_while_a_capture_stands_and_a_read_may_keep()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var provider = $"p{Guid.CreateVersion7():N}";
        var before = await store.GenerationAsync(provider, Ct);
        var delivery = Guid.CreateVersion7().ToString("N");

        var refused = await dispatcher.SendAsync(new StandInControl(provider, "ada", delivery, Refuse: true), new SystemPrincipal("ops"), Ct);
        var keptInRead = await dispatcher.SendAsync(new StandInKeepInRead(provider, "ada", "from a read"), new SystemPrincipal("ops"), Ct);

        Assert.Equal("probe.refused", refused.Error!.Code);
        Assert.Equal(before, await store.GenerationAsync(provider, Ct));
        Assert.Contains(await store.CapturedAsync(SandboxSchema.Listed, Ct), s => s.Id == delivery);
        Assert.True(keptInRead.IsSuccess, keptInRead.Error?.Message);
        Assert.True(keptInRead.Value);
        Assert.Equal("from a read", (await store.StateAsync(provider, "ada", Ct)).State);

        Assert.True((await dispatcher.SendAsync(new StandInControl(provider, "ada", Guid.CreateVersion7().ToString("N"), Refuse: false), new SystemPrincipal("ops"), Ct)).IsSuccess);
        Assert.NotEqual(before, await store.GenerationAsync(provider, Ct));
        Assert.Null((await store.StateAsync(provider, "ada", Ct)).State);
    }

    [Fact]
    public async Task A_capture_is_kept_once_its_first_answer_answering_each_a_refusal_giving_way_to_a_success()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var id = Guid.CreateVersion7().ToString("N");

        Assert.Null(await store.CaptureAsync(new CapturedDelivery(Send(id, "bo@example.com", codeBearing: true), Refused: true, null), Ct));
        var first = await store.CaptureAsync(new CapturedDelivery(Send(id, "bo@example.com", codeBearing: true), Refused: false, "\"one\""u8.ToArray()), Ct);
        var again = await store.CaptureAsync(new CapturedDelivery(Send(id, "bo@example.com", codeBearing: true), Refused: false, "\"two\""u8.ToArray()), Ct);

        Assert.Equal("\"one\""u8.ToArray(), first);
        Assert.Equal(first, again);
        Assert.Equal(1L, await postgres.CountAsync($"select count(*) from {SandboxSchema.Delivery} where id = $1 and not refused", id));
    }

    [Fact]
    public async Task A_code_is_revealed_to_its_recipient_alone_the_newest_code_first_and_a_listing_withholds_it()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var to = $"{Guid.CreateVersion7():N}@example.com";
        var (code, ordinary, other, expired) = (Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7().ToString("N"),
            Guid.CreateVersion7().ToString("N"));
        var now = DateTimeOffset.UtcNow;
        await store.CaptureAsync(new CapturedDelivery(Send(expired, to, codeBearing: true, now.AddMinutes(-2)), false, null), Ct);
        await store.CaptureAsync(new CapturedDelivery(Send(code, to, codeBearing: true, now.AddMinutes(-1)), false, null), Ct);
        await store.CaptureAsync(new CapturedDelivery(Send(ordinary, to, codeBearing: false, now, "Welcome"), false, null), Ct);
        await store.CaptureAsync(new CapturedDelivery(Send(other, $"x{to}", codeBearing: true, now), false, null), Ct);
        await postgres.ExecuteAsync($"update {SandboxSchema.Delivery} set expires_at = now() - interval '1 second' where id = '{expired}'");

        var codes = await store.CodesAsync($" {to.ToUpperInvariant()} ", 1, Ct);
        var listed = await store.CapturedAsync(SandboxSchema.Listed, Ct);

        Assert.Equal(code, Assert.Single(codes).Id);
        Assert.Equal("123456", codes[0].Text);
        Assert.Null(listed.Single(s => s.Id == code).Text);
        Assert.Equal("123456", listed.Single(s => s.Id == ordinary).Text);
        Assert.DoesNotContain(listed, s => s.Id == expired);
        await Assert.ThrowsAsync<ArgumentException>(() => store.CodesAsync(" ", 1, Ct).AsTask());
    }

    [Fact]
    public async Task Deliveries_past_their_keeping_are_swept_by_the_jobs_sweep_and_the_owners()
    {
        using var host = Build("Sandbox");
        var store = Store(host);
        var (byJobs, byOwner, kept) = (Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7().ToString("N"));
        foreach (var id in new[] { byJobs, byOwner, kept })
        {
            await store.CaptureAsync(new CapturedDelivery(Send(id, "ada@example.com", codeBearing: false), false, null), Ct);
        }

        await postgres.ExecuteAsync($"update {SandboxSchema.Delivery} set expires_at = now() - interval '1 second' where id = '{byJobs}'");
        await postgres.ExecuteAsync("begin; select set_config('levee.platform', 'on', true); select levee_idempotency_sweep_processes('oxbow_job'::regclass); commit;");
        Assert.Equal(0L, await postgres.CountAsync($"select count(*) from {SandboxSchema.Delivery} where id = $1", byJobs));

        await postgres.ExecuteAsync($"update {SandboxSchema.Delivery} set expires_at = now() - interval '1 second' where id = '{byOwner}'");
        await postgres.ExecuteAsync(LeveeSchema.SweepExpiredKeys());
        Assert.Equal(0L, await postgres.CountAsync($"select count(*) from {SandboxSchema.Delivery} where id = $1", byOwner));
        Assert.Equal(1L, await postgres.CountAsync($"select count(*) from {SandboxSchema.Delivery} where id = $1", kept));
    }

    [Fact]
    public async Task A_sandbox_Host_whose_role_isnt_granted_the_stand_ins_functions_doesnt_start()
    {
        await postgres.ExecuteAsync("revoke execute on function levee_standin_keep(text, text, text, bigint) from app");
        try
        {
            using var host = Build("Sandbox");
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));
            Assert.Contains("The runtime role isn't granted public.levee_standin_keep(text, text, text, bigint) of Levee's module sandbox", refused.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_standin_keep(text, text, text, bigint) to app");
        }
    }

    [Theory]
    [InlineData("sandbox")]
    [InlineData("collector")]
    public async Task A_reset_is_seen_by_a_second_Host_whose_cache_was_warm_on_its_very_next_read(string backend)
    {
        var root = Directory.CreateTempSubdirectory("levee-standins-");
        try
        {
            DevCollector? collector = null;
            DevHandoff? Handoff(string project)
            {
                if (collector is null)
                {
                    return null;
                }
                var launch = Guid.CreateVersion7().ToString("N");
                collector.Run.Add(new DevLaunch(launch, DevProcess.Current, [new DevRunnable(project, project, false, true, false, true, null)], OwnCredentials: true));
                return new DevHandoff(collector.Url, DevCollector.HostCredential(collector.Token, launch, project));
            }
            if (backend == "collector")
            {
                collector = await DevCollector.StartAsync(root.FullName, new DevRun(root.FullName), Ct);
            }
            await using var _ = collector;
            var environment = backend == "collector" ? "Development" : "Sandbox";
            var (shared, ring) = (new RecordingCache(), new EphemeralDataProtectionProvider());
            var asked = 0;
            // What a stand-in answers a person by: their state, as the Host's own store reads it.
            Valued Answer(IServiceProvider services, string address)
            {
                Interlocked.Increment(ref asked);
                var state = services.GetRequiredService<IStandInStore>().StateAsync("valuer", address, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                return new Valued(address, decimal.Parse(state.State ?? "100", System.Globalization.CultureInfo.InvariantCulture));
            }
            using var a = Build(environment, Answer, Handoff("src/Api/Api.csproj"), shared, ring);
            using var b = Build(environment, Answer, Handoff("src/Worker/Worker.csproj"), shared, ring);
            var (tenant, ada) = NewTenant();
            var address = $"{Guid.CreateVersion7():N} Main St";
            var (storeA, storeB) = (Store(a), Store(b));
            Assert.Equal(backend == "collector" ? typeof(CollectorStandInStore) : typeof(PostgresStandInStore), storeA.GetType());
            await storeA.KeepAsync("valuer", address, "200", (await storeA.StateAsync("valuer", address, Ct)).Generation, Ct);

            var first = await a.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, address), ada, Ct);
            var warm = await b.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, address), ada, Ct);
            Assert.Equal("200", (await storeB.StateAsync("valuer", address, Ct)).State);
            await storeA.ResetAsync("valuer", address, Ct);
            var reset = await b.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, address), ada, Ct);
            var keptAgain = await b.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadValue(tenant, address), ada, Ct);

            Assert.True(first.IsSuccess, string.Join("\n", _logs.Entries.Select(e => e.Message + " " + e.Exception)));
            Assert.Equal((200m, 200m), (first.Value, warm.Value));
            Assert.Equal(100m, reset.Value);
            Assert.Equal(100m, keptAgain.Value);
            Assert.Equal(2, asked);
            Assert.Empty(_wire.Sent);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
