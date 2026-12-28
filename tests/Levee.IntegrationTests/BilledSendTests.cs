using System.Net;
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
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>Every billed send recorded by Levee.Http, as the app's own role, whatever its operation and its call came to.</summary>
public sealed class BilledSendTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>, IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly MeterWire _wire = new();

    public void Dispose() => _wire.Dispose();

    private IHost Build(string? app = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null, Action<IServiceCollection>? database = null,
        ILoggerProvider? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.ClearProviders().AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = "list";
        if (database is not null)
        {
            database(builder.Services);
        }
        else
        {
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app ?? postgres.App));
            builder.Services.AddDbContext<SampleDbContext>((sp, o) =>
            {
                o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());
                if (interceptor is not null)
                {
                    o.AddInterceptors(interceptor);
                }
            });
        }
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

    /// <summary>A tenant's own credential and the platform's bill apart: each send names the connection it was made with, never the credential.</summary>
    [Fact]
    public async Task A_billed_send_is_recorded_with_the_connection_its_request_names_and_read_back_with_it()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m).Answers("p-2", 3m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        await dispatcher.SendAsync(new ReadMeter(tenant, "p-1", Connection: "conn-tenant-own"), ada, Ct);
        await dispatcher.SendAsync(new ReadMeter(tenant, "p-2"), ada, Ct);
        var sends = await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct);

        Assert.Equal(["conn-tenant-own", null], sends.Value!.Select(s => s.Connection));
        Assert.Equal("conn-tenant-own|", await postgres.TextAsync("select string_agg(coalesce(connection, ''), '|' order by at, id) from levee_billed_send where scope = $1", tenant));
    }

    /// <summary>A credential in two headers is one connection on the record; one in the action's send id header is refused before its record.</summary>
    [Fact]
    public async Task A_credential_in_several_headers_is_recorded_as_its_one_connection_and_one_in_the_send_ids_header_is_never_recorded()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var read = await dispatcher.SendAsync(new ReadMeter(tenant, "p-1", Connection: "conn-parts", KeyHeader: "X-Meter-Key"), ada, Ct);
        var refused = await dispatcher.SendAsync(new ReadMeter(tenant, "p-2", Connection: "conn-parts", KeyHeader: "X-Request-Id"), ada, Ct);

        Assert.Equal(2.5m, read.Value);
        Assert.Equal(LeveeErrors.Internal, refused.Error?.Code);
        Assert.Equal(("account-of-conn-parts", "key-of-conn-parts"), Assert.Single(_wire.Accounts));
        Assert.Equal("conn-parts|answered", await postgres.TextAsync("select string_agg(concat_ws('|', connection, outcome), ',') from levee_billed_send where scope = $1", tenant));
    }

    /// <summary>A token the vendor refused and the app's exchange had again: two sends, the second recorded as a retry of the first.</summary>
    [Fact]
    public async Task A_send_whose_credential_was_refused_and_had_again_is_linked_to_its_resend_and_read_back_so()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))).Answers("p-1", 4m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var read = await dispatcher.SendAsync(new ReadMeterExchanged(tenant, "p-1"), ada, Ct);
        var sends = (await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct)).Value!;

        Assert.Equal(4m, read.Value);
        Assert.Equal([(401, LeveeErrors.ProviderCredentialRefused, (Guid?)null), (200, null, sends[0].Id)], sends.Select(s => (s.Status ?? 0, s.Failure, s.RetryOf)));
        Assert.All(sends, s => Assert.Equal("conn-exchanged", s.Connection));
        Assert.Equal($"{sends[0].Id}", await postgres.TextAsync("select retry_of::text from levee_billed_send where scope = $1 and retry_of is not null", tenant));
    }

    /// <summary>
    /// Two tenants sending one send id through the platform's one vendor account: two keys, each an HMAC under the schema's
    /// secret, which the runtime role reads through its function alone, an upgrade keeps, and a Host started afresh reads alike.
    /// </summary>
    [Fact]
    public async Task Two_tenants_equal_send_ids_reach_the_vendor_as_two_keys_made_under_the_schemas_kept_secret()
    {
        var (acme, ada) = NewTenant();
        var (globex, alan) = NewTenant();
        _wire.Answers("p-1", 1m).Answers("p-1", 1m).Answers("p-1", 1m);
        using (var host = Build())
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            Assert.True((await dispatcher.SendAsync(new PinMeter(acme, "p-1", "pin:7"), ada, Ct)).IsSuccess);
            Assert.True((await dispatcher.SendAsync(new PinMeter(globex, "p-1", "pin:7"), alan, Ct)).IsSuccess);
        }
        var secret = Convert.FromHexString(await postgres.TextAsync($"select encode(secret, 'hex') from {LeveeSchema.VendorKeySecretTable}"));
        await postgres.ExecuteAsync(PostgresFixture.Upgraded() + LeveeSchema.Grants("app"));
        using (var restarted = Build())
        {
            Assert.True((await restarted.Services.GetRequiredService<Dispatcher>().SendAsync(new PinMeter(acme, "p-1", "pin:7"), ada, Ct)).IsSuccess);
        }

        var keys = _wire.Keys.ToList();
        Assert.Equal([VendorKey.Of(secret, new WorkScope(acme, ReadOnly: false), "pin:7"), VendorKey.Of(secret, new WorkScope(globex, ReadOnly: false), "pin:7"),
            VendorKey.Of(secret, new WorkScope(acme, ReadOnly: false), "pin:7")], keys);
        Assert.NotEqual(keys[0], keys[1]);
        Assert.Equal(secret, Convert.FromHexString(await postgres.TextAsync($"select encode(secret, 'hex') from {LeveeSchema.VendorKeySecretTable}")));
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var read = new NpgsqlCommand($"select secret from {LeveeSchema.VendorKeySecretTable}", app);
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task A_host_with_a_keyed_action_doesnt_start_where_the_runtime_role_isnt_granted_the_secrets_reader()
    {
        await postgres.ExecuteAsync("revoke execute on function levee_vendor_key_secret() from app");
        try
        {
            using var host = Build();

            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync(Ct));

            Assert.Contains("meter pin is keyed, and the runtime role isn't granted public.levee_vendor_key_secret()", refused.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync(LeveeSchema.Grants("app"));
        }
    }

    private static async Task<(T Value, string Cache)> KeptAsync<T>(Dispatcher dispatcher, IOperation<T> operation, Member member, Traced traced)
    {
        using var root = Traced.Root();
        var sent = await dispatcher.SendAsync(operation, member, Ct);
        var name = dispatcher.Catalog.Find(operation.GetType())!.Name;
        return (sent.Value, Assert.Single(traced.InTrace(root.TraceId), s => s.DisplayName == name).GetTagItem("levee.read_cache") as string ?? "none");
    }

    /// <summary>
    /// A send's record and its outcome commit apart from any write, and count in no generation: a tenant's kept read that bills
    /// a vendor is answered again, and drops no other read the tenant keeps.
    /// </summary>
    [Fact]
    public async Task A_tenants_kept_billed_read_is_answered_again_and_drops_no_other_kept_read()
    {
        using var traced = new Traced();
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var counted = await KeptAsync(dispatcher, new CountNotes(tenant), ada, traced);
        var paid = await KeptAsync(dispatcher, new ReadMeterCached(tenant, "p-1"), ada, traced);
        var again = await KeptAsync(dispatcher, new ReadMeterCached(tenant, "p-1"), ada, traced);
        var recounted = await KeptAsync(dispatcher, new CountNotes(tenant), ada, traced);

        Assert.Equal(((2.5m, "miss"), (2.5m, "hit")), (paid, again));
        Assert.Equal(((0, "miss"), (0, "hit")), (counted, recounted));
        Assert.Single(_wire.Sent);
        Assert.Equal(0L, await postgres.CountAsync($"select coalesce(sum(writes), 0)::bigint from {LeveeSchema.ReadGenerationTable} where partition = $1", tenant));
    }

    /// <summary>
    /// A burst of one caller's misses of a kept billed read, before any is kept, pays for one send: the rest wait on it holding
    /// no connection, and are answered what it kept.
    /// </summary>
    [Fact]
    public async Task Concurrent_misses_of_a_kept_billed_read_pay_for_one_send_and_wait_holding_no_connection()
    {
        var name = $"fill_{Guid.CreateVersion7():N}";
        using var host = Build(app: new NpgsqlConnectionStringBuilder(postgres.App) { ApplicationName = name }.ConnectionString);
        var (tenant, ada) = NewTenant();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Then(async ct =>
        {
            await answer.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"point":"p-1","value":2.5}""", System.Text.Encoding.UTF8, "application/json") };
        });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var reads = Enumerable.Range(0, 4).Select(_ => dispatcher.SendAsync(new ReadMeterCached(tenant, "p-1"), ada, Ct)).ToArray();
        await StepHosts.EventuallyAsync(() => Task.FromResult(_wire.Sent.Count == 1 && dispatcher.Waiting == 3));
        var holding = await postgres.CountAsync("select count(*) from pg_stat_activity where application_name = $1 and state <> 'idle'", name);
        answer.SetResult();

        Assert.All(await Task.WhenAll(reads), r => Assert.Equal(2.5m, r.Value));
        Assert.Equal(1, holding);
        Assert.Single(_wire.Sent);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1", tenant));
    }

    [Fact]
    public async Task A_kept_read_of_the_billed_sends_is_answered_and_never_kept()
    {
        using var traced = new Traced();
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var before = await KeptAsync(dispatcher, new ListBilledSendsKept(tenant), ada, traced);
        await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);
        var after = await KeptAsync(dispatcher, new ListBilledSendsKept(tenant), ada, traced);

        Assert.Equal([(0, "miss"), (1, "miss")], [(before.Value.Count, before.Cache), (after.Value.Count, after.Cache)]);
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

    /// <summary>
    /// The same lookup from a source's filter, before its delivery is kept: refused before anything is recorded or sent, and so
    /// from a task that runs on after the filter's own flow ended (past its timeout).
    /// </summary>
    [Fact]
    public async Task A_billed_read_from_an_inbound_filter_is_refused_before_the_wire_and_after_its_timeout_too()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 2.5m);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var filtering = new InboundFiltering("meters", new System.Runtime.CompilerServices.StrongBox<int>(), 16);
        var arrival = new InboundArrival(dispatcher, ada, filtering, "c-1", InboundBinding.InScope("c-1:1", tenant),
            new InboundEnvelope(System.Text.Encoding.UTF8.GetBytes("{}"), "POST", new Uri("https://platform.test/webhooks/meters/c-1"), _ => null), root: null);
        var later = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Result<decimal>> late;
        using (AmbientOperation.Filters(filtering))
        {
            late = Task.Run(async () =>
            {
                await later.Task;
                return await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);
            }, Ct);
        }

        var read = await arrival.ReadAsync(new ReadMeter(tenant, "p-1"), Ct);
        later.SetResult();
        var after = await late;

        Assert.Equal((false, false), (read.IsSuccess, after.IsSuccess));
        Assert.True(filtering.Failed);
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1", tenant));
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
    public async Task A_tenants_an_unscoped_operations_and_the_platforms_sends_are_read_apart()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var system = new SystemPrincipal("meter-reader");
        _wire.Answers("p-1", 1m).Answers("p-2", 2m).Answers("p-3", 3m);
        await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);
        await dispatcher.SendAsync(new ReadMeterUnscoped("p-2"), system, Ct);
        await dispatcher.SendAsync(new ReadMeterAcross("p-3"), system, Ct);
        var ids = _wire.Sent.Select(s => Guid.Parse(s.SendId!)).ToArray();

        var tenants = (await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct)).Value.Select(v => v.Id).Intersect(ids);
        var unscoped = (await dispatcher.SendAsync(new ListUnscopedBilledSends(), system, Ct)).Value.Select(v => v.Id).Intersect(ids);
        var every = (await dispatcher.SendAsync(new ListEveryBilledSend(), system, Ct)).Value.Select(v => v.Id).Intersect(ids);

        Assert.Equal([ids[0]], tenants);
        Assert.Equal([ids[1]], unscoped);
        Assert.Equal(ids.Order(), every.Order());
        Assert.Equal("''", await postgres.TextAsync("select quote_nullable(scope) from levee_billed_send where id = $1", ids[1]));
        Assert.Equal("NULL", await postgres.TextAsync("select quote_nullable(scope) from levee_billed_send where id = $1", ids[2]));
    }

    /// <summary>The writers as the fixture installs them, owned by a superuser, whom row-level security doesn't hold: they hold themselves.</summary>
    [Fact]
    public async Task Writers_owned_by_a_role_above_row_level_security_hold_themselves_to_the_transactions_scope()
    {
        var (tenant, _) = NewTenant();
        var (theirs, platform) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        async Task<object?> AsAppAsync(string scope, string platformOn, string sql)
        {
            await using var tx = await app.BeginTransactionAsync(Ct);
            await using var set = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true), set_config('levee.platform', '{platformOn}', true)", app, tx);
            await set.ExecuteNonQueryAsync(Ct);
            await using var run = new NpgsqlCommand(sql, app, tx);
            var answer = await run.ExecuteScalarAsync(Ct);
            await tx.CommitAsync(Ct);
            return answer;
        }
        await AsAppAsync("someone-else", "off", $"select levee_billed_send_begin('{theirs}', 'someone-else', 'ada', 'probe.meter_read', 'meter', 'reading', null)");
        await AsAppAsync("", "on", $"select levee_billed_send_begin('{platform}', null, 'ops', 'probe.meter_read_across', 'meter', 'reading', null)");

        var stray = await Assert.ThrowsAsync<PostgresException>(() =>
            AsAppAsync(tenant, "off", $"select levee_billed_send_begin(gen_random_uuid(), 'someone-else', 'ada', 'probe.meter_read', 'meter', 'reading', null)"));
        var closedTheirs = await AsAppAsync(tenant, "off", $"select levee_billed_send_end('{theirs}', 'answered', 200, null, true, 1)");
        var closedPlatforms = await AsAppAsync("", "off", $"select levee_billed_send_end('{platform}', 'answered', 200, null, true, 1)");

        Assert.Equal("True", await postgres.TextAsync("select r.rolsuper from pg_roles r join pg_proc p on p.proowner = r.oid where p.proname = 'levee_billed_send_begin'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, stray.SqlState);
        Assert.Equal((false, false), ((bool)closedTheirs!, (bool)closedPlatforms!));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from levee_billed_send where id = any($1) and outcome is null", new[] { theirs, platform }));
    }

    /// <summary>A trigger of anyone's skips the record's insert: no row, so the send is refused before anything leaves.</summary>
    [Fact]
    public async Task A_billed_send_whose_record_a_trigger_skipped_is_never_sent()
    {
        using var host = Build();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);
        await postgres.ExecuteAsync("""
            create function skip_billed_send() returns trigger language plpgsql as $$ begin return null; end $$;
            create trigger skip_billed_send before insert on levee_billed_send for each row execute function skip_billed_send();
            """);
        try
        {
            var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

            Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
            Assert.Empty(_wire.Sent);
        }
        finally
        {
            await postgres.ExecuteAsync("drop trigger skip_billed_send on levee_billed_send; drop function skip_billed_send();");
        }
    }

    /// <summary>A command interceptor of the app's own suppresses whatever names the writer: the record is Levee's, written past EF.</summary>
    [Fact]
    public async Task A_billed_sends_record_is_written_past_the_apps_own_command_interceptors()
    {
        using var host = Build(interceptor: new SuppressesBilledSends());
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.True(read.IsSuccess, read.Error?.Message);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));
    }

    /// <summary>A context whose database is chosen per DI scope, each scope the next of two: the operation's is the one its record is kept in.</summary>
    [Fact]
    public async Task A_billed_send_is_recorded_in_the_operations_own_database_whatever_another_scope_would_choose()
    {
        var other = await postgres.DatabaseAsync("billed_elsewhere");
        var choices = 0;
        using var host = Build(database: services => services.AddDbContext<SampleDbContext>(o =>
            o.UseNpgsql(Interlocked.Increment(ref choices) % 2 == 1 ? postgres.App : other)));
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.True(read.IsSuccess, read.Error?.Message);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));
    }

    /// <summary>
    /// An initializer of the app's sets the search path on each of its connections, which a connection made from its string
    /// lacks: the record's connection would resolve another target, so the send is refused before anything leaves.
    /// </summary>
    [Fact]
    public async Task A_billed_send_whose_record_would_resolve_another_target_is_never_sent()
    {
        using var logs = new Logs();
        using var host = Build(logs: logs, database: services =>
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(postgres.App)
                .UsePhysicalConnectionInitializer(c => Initialize(c).GetAwaiter().GetResult(), Initialize).Build());
            services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        });
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.Equal(LeveeErrors.Internal, read.Error?.Code);
        Assert.Contains(logs.Entries, e => e.Exception?.Message.Contains("its search path is \"$user\", public, not public", StringComparison.Ordinal) == true);
        Assert.Empty(_wire.Sent);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1", tenant));

        static async Task Initialize(NpgsqlConnection connection)
        {
            await using var path = new NpgsqlCommand("set search_path = public", connection);
            await path.ExecuteNonQueryAsync();
        }
    }

    /// <summary>An initializer of the app's sets the session's time zone and date style: the same server, its start the same instant.</summary>
    [Fact]
    public async Task A_billed_send_is_recorded_when_the_apps_sessions_keep_another_time_zone()
    {
        using var host = Build(database: services =>
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(postgres.App)
                .UsePhysicalConnectionInitializer(c => Initialize(c).GetAwaiter().GetResult(), Initialize).Build());
            services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        });
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.True(read.IsSuccess, read.Error?.Message);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));

        static async Task Initialize(NpgsqlConnection connection)
        {
            await using var zone = new NpgsqlCommand("set timezone = 'Pacific/Kiritimati'; set datestyle = 'German, DMY'", connection);
            await zone.ExecuteNonQueryAsync();
        }
    }

    /// <summary>A password the app's data source provides asynchronously alone, as a cloud's token provider does.</summary>
    [Fact]
    public async Task A_billed_send_is_recorded_when_the_apps_password_is_provided_asynchronously_alone()
    {
        var password = new NpgsqlConnectionStringBuilder(postgres.App).Password!;
        using var host = Build(database: services =>
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(postgres.App) { Password = null }.ConnectionString)
                .UsePasswordProvider(_ => throw new InvalidOperationException("Only asynchronously."), (_, _) => ValueTask.FromResult(password)).Build());
            services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        });
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        Assert.True(read.IsSuccess, read.Error?.Message);
        Assert.Equal($"meter|reading|probe.meter_read|{ada.Subject}|answered|200|-|true|1", await RowAsync(tenant));
    }

    /// <summary>A pool of one connection, which the operation holds: the record's connection is from a pool of its own.</summary>
    [Fact]
    public async Task A_billed_send_is_recorded_when_the_operations_pool_is_at_capacity()
    {
        using var host = Build(new NpgsqlConnectionStringBuilder(postgres.App) { MaxPoolSize = 2, Timeout = 3 }.ConnectionString);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        for (var i = 0; i < 6; i++)
        {
            _wire.Answers($"p-{i}", i);
        }

        var reads = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => dispatcher.SendAsync(new ReadMeter(tenant, $"p-{i}"), ada, Ct)));

        Assert.All(reads, r => Assert.True(r.IsSuccess, r.Error?.Message));
        Assert.Equal(6, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1 and outcome = 'answered'", tenant));
    }

    /// <summary>
    /// The app login held to three connections, its data source registered for the provider to take (<c>UseNpgsql()</c>):
    /// two for operations, so a third waits while both are held, and one kept beside them, which each send's record
    /// takes while its operation holds the last of the two.
    /// </summary>
    [Fact]
    public async Task A_billed_send_is_recorded_at_its_logins_ceiling_on_the_connection_kept_beside_it()
    {
        var application = $"c{Guid.CreateVersion7():N}";
        var settings = LoginCeilingTests.Settings(postgres, ("Postgres:Logins:app:MaxConnections", "3"));
        var production = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Production };
        using var host = Build(database: services =>
        {
            services.AddSingleton(_ => LeveeDataSource.Create(settings, production, "app",
                o => o.Builder = b => b.ConnectionStringBuilder.ApplicationName = application));
            services.AddDbContext<SampleDbContext>(o => o.UseNpgsql());
        });
        var source = host.Services.GetRequiredService<NpgsqlDataSource>();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        for (var i = 0; i < 6; i++)
        {
            _wire.Answers($"p-{i}", i);
        }

        await using (var held = await source.OpenConnectionAsync(Ct))
        {
            await using (var second = await source.OpenConnectionAsync(Ct))
            {
                using var waited = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                waited.CancelAfter(TimeSpan.FromSeconds(1));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.OpenConnectionAsync(waited.Token).AsTask());
            }
            var reads = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => dispatcher.SendAsync(new ReadMeter(tenant, $"p-{i}"), ada, Ct)));

            Assert.All(reads, r => Assert.True(r.IsSuccess, r.Error?.Message));
            Assert.Equal(3, await LoginCeilingTests.SessionsAsync(postgres, application));
        }
        Assert.True(DatabaseTls.Made.TryGetValue(source, out var made) && made.Beside.IsValueCreated);
        Assert.Equal(6, await postgres.CountAsync("select count(*) from levee_billed_send where scope = $1 and outcome = 'answered'", tenant));
    }

    [Fact]
    public async Task A_tenants_range_of_billed_sends_is_served_by_its_scope_and_time_and_the_platforms_by_time()
    {
        var (tenant, ada) = NewTenant();
        await postgres.ExecuteAsync($"""
            insert into levee_billed_send (id, at, scope, subject, operation, provider, action)
              select gen_random_uuid(), now() - (n * 3 || ' seconds')::interval, case when n <= 40 then '{tenant}' else 't-' || (n % 50) end, 'ada', 'probe.meter_read', 'meter', 'reading'
              from generate_series(1, 20000) n;
            analyze levee_billed_send;
            """);
        var sent = new Commands();
        using var host = Build(interceptor: sent);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.Equal(40, (await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct)).Value.Count);
        var tenants = sent.Read.Last(c => c.Text.Contains("levee_billed_send", StringComparison.Ordinal));
        await dispatcher.SendAsync(new ListEveryBilledSend(), new SystemPrincipal("ops"), Ct);
        var platforms = sent.Read.Last(c => c.Text.Contains("levee_billed_send", StringComparison.Ordinal));

        var tenantPlan = await PlanAsync(tenants, tenant, platform: false);
        var platformPlan = await PlanAsync(platforms, "", platform: true);

        Assert.Contains("\"Index Name\": \"levee_billed_send_scope_at\"", tenantPlan, StringComparison.Ordinal);
        Assert.Contains("\"Index Name\": \"levee_billed_send_at\"", platformPlan, StringComparison.Ordinal);
    }

    private async Task<string> PlanAsync((string Text, IReadOnlyList<(string Name, object? Value)> Parameters) read, string scope, bool platform)
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scoped = new NpgsqlCommand($"select set_config('levee.scope', '{scope}', true), set_config('levee.platform', '{(platform ? "on" : "off")}', true)", connection, tx))
        {
            await scoped.ExecuteNonQueryAsync(Ct);
        }
        await using var explain = new NpgsqlCommand("explain (format json) " + read.Text, connection, tx);
        // A range of a minute out of hours, as a month's reconciliation is out of a year's.
        var range = new object[] { DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow };
        foreach (var ((name, value), i) in read.Parameters.Select((p, i) => (p, i)))
        {
            explain.Parameters.AddWithValue(name, i < 2 ? range[i] : value ?? DBNull.Value);
        }
        return (string)(await explain.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task An_admission_reads_the_billed_sends_of_the_scope_it_admits_in()
    {
        using var host = Build(database: services =>
        {
            services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
            services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
            services.AddScoped<IAdmission, CountsBilledSends>();
        });
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-1", 1m);
        await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

        var listed = await dispatcher.SendAsync(new ListBilledSends(tenant), ada, Ct);

        Assert.True(listed.IsSuccess, listed.Error?.Message);
        Assert.Equal(1, CountsBilledSends.Seen[tenant]);
    }

    /// <summary>The outcome can't be written, and the log sink throws as it's told so: the vendor's answer stands.</summary>
    [Fact]
    public async Task A_lost_outcome_told_to_a_log_that_throws_leaves_the_vendors_answer_as_it_was()
    {
        using var host = Build(logs: new ThrowingLogs());
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        _wire.Answers("p-0", 1m).Answers("p-1", 2.5m);
        // Its first operation checks the database as the Host's start would; the writer goes after.
        Assert.True((await dispatcher.SendAsync(new ReadMeter(tenant, "p-0"), ada, Ct)).IsSuccess);
        await postgres.ExecuteAsync("revoke execute on function levee_billed_send_end(uuid, text, integer, text, boolean, integer) from app");
        try
        {
            var read = await dispatcher.SendAsync(new ReadMeter(tenant, "p-1"), ada, Ct);

            Assert.Equal(2.5m, read.Value);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_billed_send_end(uuid, text, integer, text, boolean, integer) to app");
        }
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
        const string objects = "table public.levee_billed_send, function public.levee_billed_send_begin(uuid,text,text,text,text,text,text,uuid,text), "
            + "function public.levee_billed_send_end(uuid,text,integer,text,boolean,integer), "
            // What the writers count each send in: one owner's, as the writers are.
            + "table public.levee_read_generation, function public.levee_read_generation_count(text)";
        // With the scope functions production's owner owns beside its writers, which only their owner and those granted them may run.
        await postgres.ExecuteAsync("create role billed_definer nosuperuser nobypassrls; grant usage on schema public to billed_definer; "
            + "grant execute on function public.levee_scope(), public.levee_platform(), public.levee_holder(), public.levee_holders_any() to billed_definer;");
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
                select levee_billed_send_begin('{id}', '{tenant}', 'ada', 'probe.meter_read', 'meter', 'reading', null, null, 'https://hooks.tenant.test');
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
                select levee_billed_send_begin('{open}', '{tenant}', 'ada', 'probe.meter_read', 'meter', 'reading', null);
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
                select levee_billed_send_begin(gen_random_uuid(), 'someone-else', 'ada', 'probe.meter_read', 'meter', 'reading', null, null, 'https://hooks.tenant.test');
                """, app);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => stray.ExecuteNonQueryAsync(Ct))).SqlState);

            Assert.Equal("failed|false|https://hooks.tenant.test", await postgres.TextAsync("select outcome || '|' || may_have_reached || '|' || origin from levee_billed_send where id = $1", id));
            // An earlier release's writer, forwarding to this one's, names no origin.
            Assert.Equal("-|-", await postgres.TextAsync("select coalesce(outcome, '-') || '|' || coalesce(origin, '-') from levee_billed_send where id = $1", open));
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
    /// <summary>
    /// Upgraded, then granted by alpha.5's own grants: they never name the record (its policies aren't an app table's), so the
    /// role can't read it and the Host doesn't start; granted more than its read by hand, it doesn't either; this release's
    /// grants put both right.
    /// </summary>
    [Fact]
    public async Task A_host_doesnt_start_on_stale_or_excess_grants_of_the_billed_sends_record()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "alpha.5");
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), ct));
        await AsOwner(SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await AsOwner(PostgresFixture.SchemaUpgrade);
        await AsOwner(PostgresFixture.Modules);
        var stale = await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), ct);
        var app = new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "jobs", Password = "jobs" }.ConnectionString;
        using var wire = new MeterWire();
        async Task<Exception?> StartAsync()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration["Sample:BannedWords"] = "list";
            builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(app));
            builder.Services.AddLeveeOperations(builder.Configuration);
            builder.Services.AddLeveePostgres<SampleDbContext>();
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs));
            builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
            builder.Services.AddLeveeProvider<MeterApi>(http => http.BaseAddress = new Uri("https://meter.test/")).ConfigurePrimaryHttpMessageHandler(() => wire);
            using var host = builder.Build();
            var failure = await Record.ExceptionAsync(() => host.StartAsync(ct));
            if (failure is null)
            {
                await host.StopAsync(ct);
            }
            return failure;
        }

        await AsOwner(stale);
        var staleStart = await StartAsync();
        await AsOwner(PostgresFixture.Grants + "\ngrant insert, update on public.levee_billed_send to app;");
        var excessStart = await StartAsync();
        await AsOwner(PostgresFixture.Grants + "\ngrant update (outcome, status) on public.levee_billed_send to app;");
        var columnStart = await StartAsync();
        await AsOwner(PostgresFixture.Grants + "\nrevoke execute on function public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint) from app;");
        var jobWriterStart = await StartAsync();
        await AsOwner(PostgresFixture.Grants);
        var grantedStart = await StartAsync();

        Assert.Contains("meter reading, meter reading.exchanged are billed, and the runtime role isn't granted public.levee_billed_send's read and its writers", staleStart?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("meter reading, meter reading.exchanged are billed, and the runtime role may write public.levee_billed_send past its writers", excessStart?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("meter reading, meter reading.exchanged are billed, and the runtime role may write public.levee_billed_send past its writers", columnStart?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("meter reading, meter reading.exchanged are billed, and the runtime role isn't granted public.levee_billed_send's read and its writers", jobWriterStart?.Message ?? "", StringComparison.Ordinal);
        Assert.Null(grantedStart);
    }

    /// <summary>
    /// From alpha.5, with no record at all; from alpha.6, with a record whose writer keeps no connection; from alpha.6.1, with
    /// one whose writer keeps no send retried.
    /// </summary>
    [Theory]
    [InlineData("alpha.5")]
    [InlineData("alpha.6")]
    [InlineData("alpha.6.1")]
    public async Task A_host_with_a_billed_action_doesnt_start_until_the_installation_is_upgraded_then_records(string release)
    {
        var ct = TestContext.Current.CancellationToken;
        using var tls = PostgresTls.Make();
        await using var container = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await container.StartAsync(ct);
        async Task AsOwner(string sql)
        {
            await using var connection = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", release);
        await AsOwner("create role app login password 'app' nosuperuser nobypassrls nocreatedb nocreaterole; create role jobs login password 'jobs' nosuperuser nobypassrls nocreatedb nocreaterole; revoke create on schema public from public;");
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), ct));
        await AsOwner(SampleDbContext.Sql + PostgresFixture.SampleHeld);
        await AsOwner(await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), ct));
        var app = new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "app", Password = "app" }.ConnectionString;
        var jobs = new NpgsqlConnectionStringBuilder(tls.Verified(container.GetConnectionString())) { Username = "jobs", Password = "jobs" }.ConnectionString;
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
        const string refusal = "meter reading, meter reading.exchanged are billed, and public's Levee schema has no levee_billed_send or its writers as this release writes them (an installation from before 0.10.0)";
        var ada = new Member("ada@acme", "acme");
        if (release != "alpha.5")
        {
            // A send recorded before: its row is kept as it was, naming no origin.
            await AsOwner("insert into levee_billed_send (id, at, scope, subject, operation, provider, action) values ('0190a1b2-0000-7000-8000-0000000000b0', now(), 'acme', 'ada', 'probe.meter_read', 'meter', 'reading')");
        }

        using (var starting = Build())
        {
            var refused = await Record.ExceptionAsync(() => starting.StartAsync(ct));
            Assert.Contains(refusal, refused?.ToString() ?? "", StringComparison.Ordinal);
        }
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var before = await dispatcher.SendAsync(new ReadMeter("acme", "p-1"), ada, ct);
        await AsOwner(PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        // The upgrade alone grants every writer to the runtime role it names: an instance of any release keeps recording
        // before the grants are run again.
        await using (var upgraded = new NpgsqlConnection(tls.Verified(container.GetConnectionString())))
        {
            await upgraded.OpenAsync(ct);
            await using var writers = new NpgsqlCommand("""
                select bool_and(coalesce(has_function_privilege('app', to_regprocedure(w), 'execute'), false)) from unnest(array[
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text, regclass, bigint)',
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, regclass, bigint)',
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid, text)',
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text, text, uuid)',
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text, text)',
                  'public.levee_billed_send_begin(uuid, text, text, text, text, text)',
                  'public.levee_billed_send_end(uuid, text, integer, text, boolean, integer)']) as w
                """, upgraded);
            Assert.Equal(true, await writers.ExecuteScalarAsync(ct));
        }
        await AsOwner(PostgresFixture.Grants);
        var after = await dispatcher.SendAsync(new ReadMeter("acme", "p-1", Connection: "conn-1"), ada, ct);

        Assert.Equal(LeveeErrors.Internal, before.Error?.Code);
        Assert.Contains(logs.Entries, e => e.Exception?.Message.Contains(refusal, StringComparison.Ordinal) == true);
        Assert.True(after.IsSuccess, string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString()).OfType<string>()));
        Assert.Equal(1m, after.Value);
        Assert.Single(wire.Sent);
        await using var owner = new NpgsqlConnection(tls.Verified(container.GetConnectionString()));
        await owner.OpenAsync(ct);
        await using var recorded = new NpgsqlCommand("select count(*) from levee_billed_send where outcome = 'answered' and connection = 'conn-1'", owner);
        Assert.Equal(1L, await recorded.ExecuteScalarAsync(ct));

        // An instance of alpha.6 still running through the upgrade: its start check finds its writer granted, and records by it.
        await using var alpha6 = new NpgsqlConnection(app);
        await alpha6.OpenAsync(ct);
        await using var tx = await alpha6.BeginTransactionAsync(ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", alpha6, tx))
        {
            await scoped.ExecuteNonQueryAsync(ct);
        }
        await using (var granted = new NpgsqlCommand("select has_function_privilege(to_regprocedure('public.levee_billed_send_begin(uuid, text, text, text, text, text)'), 'execute')", alpha6, tx))
        {
            Assert.Equal(true, await granted.ExecuteScalarAsync(ct));
        }
        await using (var begin = new NpgsqlCommand("select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000006', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading')", alpha6, tx))
        {
            await begin.ExecuteScalarAsync(ct);
        }
        await tx.CommitAsync(ct);
        await using var kept = new NpgsqlCommand("select coalesce(connection, 'none') from levee_billed_send where id = '0190a1b2-0000-7000-8000-000000000006'", owner);
        Assert.Equal("none", await kept.ExecuteScalarAsync(ct));

        // An instance of alpha.6.1 the same: its writer, which names a connection and no send retried, granted and recording.
        await using var tx61 = await alpha6.BeginTransactionAsync(ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", alpha6, tx61))
        {
            await scoped.ExecuteNonQueryAsync(ct);
        }
        await using (var begin = new NpgsqlCommand("select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000061', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading', 'conn-61')", alpha6, tx61))
        {
            await begin.ExecuteScalarAsync(ct);
        }
        await tx61.CommitAsync(ct);
        await using var kept61 = new NpgsqlCommand("select connection || '|' || coalesce(retry_of::text, 'none') from levee_billed_send where id = '0190a1b2-0000-7000-8000-000000000061'", owner);
        Assert.Equal("conn-61|none", await kept61.ExecuteScalarAsync(ct));

        // An instance of 0.9.0 the same: its writers, which name no origin, one of them a job's; and this release's job writer.
        await using var tx09 = await alpha6.BeginTransactionAsync(ct);
        await using (var scoped = new NpgsqlCommand("select set_config('levee.scope', 'acme', true), set_config('levee.platform', 'off', true)", alpha6, tx09))
        {
            await scoped.ExecuteNonQueryAsync(ct);
        }
        await using (var begin = new NpgsqlCommand("""
            select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000090', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading', 'conn-9',
              '0190a1b2-0000-7000-8000-000000000061');
            select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000091', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading', null, null,
              'public.oxbow_job'::regclass, 91);
            select public.levee_billed_send_begin('0190a1b2-0000-7000-8000-000000000100', 'acme', 'ada', 'probe.meter_read', 'meter', 'reading', null, null,
              'https://hooks.tenant.test', 'public.oxbow_job'::regclass, 100)
            """, alpha6, tx09))
        {
            await begin.ExecuteNonQueryAsync(ct);
        }
        await tx09.CommitAsync(ct);
        await using var kept09 = new NpgsqlCommand("""
            select string_agg(right(id::text, 3) || ':' || coalesce(origin, 'none') || ',' || coalesce(retry_of::text, 'none') || ',' || coalesce(job_id::text, 'none'), ' ' order by id)
            from levee_billed_send where id in ('0190a1b2-0000-7000-8000-0000000000b0', '0190a1b2-0000-7000-8000-000000000090', '0190a1b2-0000-7000-8000-000000000091',
              '0190a1b2-0000-7000-8000-000000000100')
            """, owner);
        var recordedBefore = release == "alpha.5" ? "" : "0b0:none,none,none ";
        Assert.Equal($"090:none,0190a1b2-0000-7000-8000-000000000061,none 091:none,none,91 {recordedBefore}100:https://hooks.tenant.test,none,100",
            await kept09.ExecuteScalarAsync(ct));
    }
}
