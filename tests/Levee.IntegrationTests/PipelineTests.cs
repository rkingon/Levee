using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Oxbow;
using Sample.Adapters;
using Sample.Contracts;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed class PipelineTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(bool work = false, string? bannedWords = "list", bool seal = false, ILoggerProvider? logs = null, string? translations = null,
        Action<IServiceCollection>? more = null)
    {
        var builder = Host.CreateApplicationBuilder();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }
        builder.Configuration["Sample:BannedWords"] = bannedWords;
        builder.Configuration["Sample:Translations"] = translations;
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(builder.Configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddDataProtection();
        services.AddLeveeOxbow(postgres.JobsSource, o =>
            {
                if (work)
                {
                    o.Queues["default"] = new QueueOptions { MaxWorkers = 2 };
                }
            })
            .AddLeveeJobs(sealSecrets: seal)
            .AddWorker<Ping, PingWorker>()
            .AddArgsEncryption(o => o.UniqueKeySecret = PostgresFixture.UniqueKeySecret);
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        services.AddScoped<IJobPrincipals, RestoreMembers>();
        more?.Invoke(services);
        return builder.Build();
    }

    [Fact]
    public async Task A_note_is_held_to_its_text_however_its_text_is_set()
    {
        using var host = Build(bannedWords: "list");
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "fine"), ada, Ct)).Value;

        var edited = await dispatcher.SendAsync(new EditNote(note.Id, acme, "spam", note.Version), ada, Ct);

        Assert.Equal("note.banned", edited.Error!.Code);
    }

    [Fact]
    public async Task A_signal_reaches_its_scopes_subscriptions_when_its_operation_commits_and_never_when_it_rolls_back()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, hank) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var acmeWatch = (await dispatcher.SubscribeAsync(new WatchSignals(acme), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        var globexWatch = (await dispatcher.SubscribeAsync(new WatchSignals(globex), hank, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        async Task<string> Next(IAsyncEnumerator<string> watch)
        {
            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct));
            return watch.Current;
        }

        // A cold listener: nothing has listened in this process before the first watch, and nothing is warmed up.
        Assert.Equal("ready", await Next(acmeWatch));
        Assert.Equal("ready", await Next(globexWatch));
        Assert.True((await dispatcher.SendAsync(new SignalProbe(acme, "first", Refuse: false), ada, Ct)).IsSuccess);
        Assert.False((await dispatcher.SendAsync(new SignalProbe(acme, "rolled_back", Refuse: true), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignalProbe(globex, "theirs", Refuse: false), hank, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignalProbe(acme, "second", Refuse: false), ada, Ct)).IsSuccess);

        Assert.Equal("first", await Next(acmeWatch));
        Assert.Equal("second", await Next(acmeWatch));
        Assert.Equal("theirs", await Next(globexWatch));
        await watching.CancelAsync();
    }

    [Fact]
    public async Task A_subscription_reads_again_when_the_listening_connection_comes_back()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = (await dispatcher.SubscribeAsync(new WatchSignals(acme), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await watch.MoveNextAsync());

        // What committed while nothing listened can't be known: the watch is told to read again.
        await postgres.ExecuteAsync("select pg_terminate_backend(pid) from pg_stat_activity where query = 'listen levee_signals'");
        // A watch opened while it's down says it's ready only once Levee listens again.
        var late = (await dispatcher.SubscribeAsync(new WatchSignals(acme), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await late.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.True((await dispatcher.SendAsync(new SignalProbe(acme, "after", Refuse: false), ada, Ct)).IsSuccess);

        Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.Equal("*", watch.Current);
        // Either it hears the change, or (the drop not yet noticed as it opened) the read-again that covers it.
        var heard = new List<string>();
        while (!heard.Contains("after") && !heard.Contains("*") && await late.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Ct))
        {
            heard.Add(late.Current);
        }
        Assert.True(heard.Contains("after") || heard.Contains("*"), string.Join(",", heard));
        await watching.CancelAsync();
    }

    [Fact]
    public async Task A_watch_that_falls_behind_is_told_to_read_again_before_what_it_kept()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = (await dispatcher.SubscribeAsync(new WatchSignals(acme), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await watch.MoveNextAsync());
        var sent = SignalHub<SampleDbContext>.Capacity + 100;

        // Unread, the watch holds the newest it can and loses the oldest.
        await postgres.ExecuteAsync(
            $"select pg_notify('levee_signals', json_build_object('kind', 'notes.changed', 'key', i::text, 'scope', '{acme}')::text) from generate_series(1, {sent}) i");
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        var heard = new List<string>();
        while (!heard.Contains($"{sent}") && await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct))
        {
            heard.Add(watch.Current);
        }
        Assert.Equal("*", heard[0]);
        Assert.Equal($"{sent - SignalHub<SampleDbContext>.Capacity + 1}", heard[1]);
        Assert.DoesNotContain("1", heard);
        Assert.Single(heard, h => h == "*");
        await watching.CancelAsync();
    }

    [Fact]
    public async Task A_signal_with_no_key_commits_with_its_operation()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new SignalProbe(acme, null, Refuse: false), ada, Ct);

        Assert.True(sent.IsSuccess, sent.IsSuccess ? null : sent.Error.Message);
    }

    [Fact]
    public async Task A_platform_operations_signal_names_the_scope_it_changed()
    {
        using var host = Build();
        var (acme, _) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // With no scope it would reach every unscoped (anyone's) watcher and none of acme's.
        var unnamed = await dispatcher.SendAsync(new PlatformSignal(null, "x"), new SystemPrincipal("ops"), Ct);
        Assert.False(unnamed.IsSuccess);
        var named = await dispatcher.SendAsync(new PlatformSignal(acme, "x"), new SystemPrincipal("ops"), Ct);
        Assert.True(named.IsSuccess, named.IsSuccess ? null : named.Error.Message);
    }

    [Fact]
    public async Task A_watch_outside_a_subscription_is_refused()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IChangeSignals>().WatchAsync("notes.changed", Ct));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task A_process_is_queued_only_if_the_operation_that_starts_it_commits(bool refuse, long queued)
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var started = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteProcess(acme, "step", refuse), ada, Ct);

        Assert.Equal(!refuse, started.IsSuccess);
        Assert.Equal(queued, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%'", acme));
    }

    [Fact]
    public async Task A_process_runs_as_its_starter_in_its_scope()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartNoteProcess(acme, "step", Refuse: false), ada, Ct);

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state = 'completed'", acme), 1);
        Assert.Equal(2, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create' and subject = $2", acme, ada.Subject));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_process_stays_in_the_scope_it_was_started_in_unless_the_platform_started_it(bool platform, long written)
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();
        var system = new SystemPrincipal("cron");

        // The system may act in every tenant; a process it starts from acme's operation still stays in acme.
        var started = platform
            ? await dispatcher.SendAsync(new StartPlatformProcess(globex), system, Ct)
            : await dispatcher.SendAsync(new StartStrayProcess(acme, globex), system, Ct);

        Assert.True(started.IsSuccess, started.IsSuccess ? null : started.Error.Message);
        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 1);
        Assert.Equal(written, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_is_confined_by_whatever_path_its_principal_reaches_the_dispatcher()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();

        // Its principal, handed to code holding the Dispatcher rather than sent through its context.
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartHandedProcess(acme, globex), new SystemPrincipal("cron"), Ct)).IsSuccess);

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 1);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        Assert.Contains("scope.violation", await postgres.TextAsync("select errors::text from oxbow_job where args::text like '%' || $1 || '%'", globex), StringComparison.Ordinal);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Runs_restored_as_one_principal_object_are_each_confined_to_their_own_scope()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var (globex, _) = NewTenant();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        // Both restored as the same object. Acme's run is confined to acme and held; globex's then runs (confined to globex)
        // and writes; acme's, let go, tries globex.
        Assert.True((await dispatcher.SendAsync(new StartHandedProcess(acme, globex, Hold: true), new SystemPrincipal("cached"), Ct)).IsSuccess);
        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state = 'running'", globex), 1);
        Assert.True((await dispatcher.SendAsync(new StartHandedProcess(globex, globex), new SystemPrincipal("cached"), Ct)).IsSuccess);
        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", globex), 1);
        HandedProcess.Gates.GetOrAdd(globex, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        await Until(() => postgres.CountAsync("select count(*) from oxbow_job where kind = 'levee_process' and args::text like '%' || $1 || '%' and state in ('completed', 'discarded')", globex), 2);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_process_that_snoozes_before_its_first_await_runs_again()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new StartEagerSnooze(acme), ada, Ct);

        await Until(() => postgres.CountAsync("select count(*) from notes where tenant = $1", acme), 1);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'after snooze'", acme));
        await host.StopAsync(Ct);
    }

    private static async Task Until(Func<Task<long>> count, long expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        long seen;
        while ((seen = await count()) < expected)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Waited 30s for {expected}, saw {seen}.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task An_unscoped_operation_sees_no_tenants_rows_and_a_platform_one_sees_them_all()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "mine"), ada, Ct)).IsSuccess);

        var none = await dispatcher.SendAsync(new CountUnscoped(), new SystemPrincipal("anyone"), Ct);
        var all = await dispatcher.SendAsync(new CountPlatform(), new SystemPrincipal("operator"), Ct);

        Assert.Equal(0, none.Value);
        Assert.True(all.Value >= 1);
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.NewGuid():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_write_commits_with_its_audit_and_reads_see_only_their_scope()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();

        var created = await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), acme, " milk "), ada, Ct);
        var mine = await dispatcher.SendAsync(new ListNotes(acme), ada, Ct);
        var theirs = await dispatcher.SendAsync(new ListNotes(globex), bob, Ct);

        Assert.Equal("milk", created.Value.Text);
        Assert.Equal([created.Value.Id], mine.Value.Select(n => n.Id));
        Assert.Empty(theirs.Value);
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create'", acme));
    }

    [Theory]
    [InlineData("list", "note.banned")]
    [InlineData("none", null)]
    public async Task A_setting_chooses_which_adapter_serves_a_port(string bannedWords, string? refusal)
    {
        using var host = Build(bannedWords: bannedWords);
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "buy spam"), ada, Ct);

        Assert.Equal(refusal, result.Error?.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("shouty")]
    public async Task A_port_without_a_valid_setting_fails_at_startup(string? bannedWords)
    {
        using var host = Build(bannedWords: bannedWords);

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords: one of list, none", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_setting_the_host_lacks_is_named_in_the_one_refusal_of_its_start()
    {
        using var host = Build(bannedWords: null, translations: "lingo");
        host.Services.GetRequiredService<IConfiguration>()["Sample:Notes:Listed"] = "many";

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Url (Lingo__Url), LingoSettings.Url: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Key (Lingo__Key), LingoSettings.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sample:Notes:Listed (Sample__Notes__Listed), NoteSettings.Listed: 'many' isn't a whole number", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hosted_service_taking_a_record_doesnt_narrow_the_refusal_to_that_record()
    {
        // .NET makes every hosted service before the start's own check runs, so the record is resolved first.
        using var host = Build(bannedWords: null, translations: "lingo", more: services => services.AddHostedService<BatchWorker>());
        host.Services.GetRequiredService<IConfiguration>()["Probe:Batch:Size"] = "lots";

        // Not an OptionsValidationException: Levee's core holds no Options, and the record's own resolution throws it.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Probe:Batch:Size (Probe__Batch__Size), BatchSettings.Size: 'lots' isn't a whole number", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Key (Lingo__Key), LingoSettings.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapters_settings_arent_asked_of_a_host_that_doesnt_choose_it()
    {
        using var host = Build(translations: "none");

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>A process that never starts its host, but isn't a Tool, is held to every setting before its first operation.</summary>
    [Fact]
    public void A_host_never_started_is_refused_its_first_operation()
    {
        using var host = Build(bannedWords: null);

        var refused = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<Dispatcher>());

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denied_caller_changes_nothing()
    {
        using var host = Build();
        var (acme, _) = NewTenant();
        var (_, bob) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "milk"), bob, Ct);

        Assert.Equal("access.tenant", result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_audit where scope = $1", acme));
    }

    [Fact]
    public async Task A_read_that_writes_fails_at_the_database()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new Sneak(acme), ada, Ct);

        Assert.Equal(LeveeErrors.UndeclaredWrite, result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
    }

    [Fact]
    public async Task A_write_outside_its_scope_fails_at_the_database()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, _) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new Trespass(acme, globex), ada, Ct);

        Assert.Equal(LeveeErrors.ScopeViolation, result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where tenant = $1", globex));
    }

    [Fact]
    public async Task The_audit_is_append_only_even_to_its_owner()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "milk"), ada, Ct);

        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync($"delete from levee_audit where scope = '{acme}'"));
    }

    [Fact]
    public async Task A_job_commits_or_rolls_back_with_its_operation()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var (globex, bob) = NewTenant();

        var queued = await dispatcher.SendAsync(new CreateNoteLater(acme, "milk"), ada, Ct);
        var refused = await dispatcher.SendAsync(new EnqueueThenRefuse(globex), bob, Ct);

        Assert.True(queued.IsSuccess);
        Assert.Equal("probe.refused", refused.Error!.Code);
        const string Jobs = "select count(*) from oxbow_job where kind = 'levee_operation' and args->'input'->>'tenant' = $1";
        Assert.Equal(1, await postgres.CountAsync(Jobs, acme));
        Assert.Equal(0, await postgres.CountAsync(Jobs, globex));
    }

    [Fact]
    public async Task A_repeated_create_conflicts_instead_of_writing_twice()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        var create = new CreateNote(Guid.CreateVersion7(), acme, "milk");

        await dispatcher.SendAsync(create, ada, Ct);
        var again = await dispatcher.SendAsync(create, ada, Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Conflict), (again.Error!.Kind, again.Error.Code));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1", acme));
    }

    [Fact]
    public async Task An_enqueue_is_authorized_as_its_caller()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();
        var (globex, _) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueElsewhere(acme, globex), ada, Ct);

        Assert.Equal("access.tenant", result.Error!.Code);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args->'input'->>'tenant' = $1", globex));
    }

    [Theory]
    [InlineData("40001", LeveeErrors.Contention)]
    [InlineData("40P01", LeveeErrors.Contention)]
    [InlineData("57P03", LeveeErrors.StoreUnavailable)]
    // The server stopped it (an operator's cancel or a statement timeout, a shutdown), at a statement or at COMMIT.
    [InlineData("57014", LeveeErrors.StoreUnavailable)]
    [InlineData("57P01", LeveeErrors.StoreUnavailable)]
    [InlineData("57P02", LeveeErrors.StoreUnavailable)]
    public async Task Contention_and_an_unready_store_are_unavailable_so_callers_and_jobs_retry(string sqlState, string code)
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        var failed = new DbUpdateException("save failed", new PostgresException("no", "ERROR", "ERROR", sqlState));

        Assert.Equal((ErrorKind.Unavailable, code, true), store.Classify(failed) is { } e ? (e.Kind, e.Code, e.Transient) : default);
    }

    [Theory]
    [InlineData("23514")]
    [InlineData("23503")]
    [InlineData("23502")]
    [InlineData("P0001")]
    public async Task A_rule_the_store_holds_is_a_conflict_no_retry_can_fix(string sqlState)
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        var refused = store.Classify(new DbUpdateException("commit failed", new PostgresException("no", "ERROR", "ERROR", sqlState)));

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ConstraintViolation, false), (refused!.Kind, refused.Code, refused.Transient));
    }

    [Fact]
    public async Task Levees_schema_lives_where_the_app_keeps_its_tables()
    {
        await postgres.ExecuteAsync("create schema elsewhere; create table elsewhere.things (id int primary key, tenant text not null);");
        await postgres.ExecuteAsync(LeveeSchema.Create("elsewhere") + LeveeSchema.Isolation("elsewhere.things", "tenant", schema: "elsewhere"));

        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = 'elsewhere' and p.proname = 'levee_scope'"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_tables where schemaname = 'elsewhere' and tablename = 'levee_audit'"));
        Assert.Equal(1, await postgres.CountAsync("select count(*) from pg_policies where schemaname = 'elsewhere' and tablename = 'things'"));
    }

    [Fact]
    public async Task An_unreachable_store_is_unavailable()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();

        Assert.Equal(LeveeErrors.StoreUnavailable, store.Classify(new NpgsqlException("down", new TimeoutException()))?.Code);
        Assert.Null(store.Classify(new InvalidOperationException("a bug")));
        // The caller's own cancel, which Npgsql carries the server's 57014 inside: the dispatcher's to answer, not the store's.
        Assert.Null(store.Classify(new OperationCanceledException("cancelled", new PostgresException("canceling statement", "ERROR", "ERROR", "57014"))));
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.Stale), store.Classify(new DbUpdateConcurrencyException("0 rows")) is { } stale ? (stale.Kind, stale.Code) : default);
        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidValue),
            store.Classify(new PostgresException("invalid input syntax for type uuid", "ERROR", "ERROR", PostgresErrorCodes.InvalidTextRepresentation)) is { } value ? (value.Kind, value.Code) : default);
    }

    [Theory]
    [InlineData(Unfit.Repeats, "Idempotency.None")]
    [InlineData(Unfit.Secret, "is a secret")]
    [InlineData(Unfit.Streams, "streams")]
    public async Task An_operation_unfit_to_run_as_a_job_is_refused(Unfit unfit, string why)
    {
        var logs = new Logs();
        using var host = Build(logs: logs);
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueUnfit(acme, unfit), ada, Ct);

        // A bug, not a refusal: the caller gets only the trace; the log has why, under it.
        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal), (result.Error!.Kind, result.Error.Code));
        var logged = Assert.Single(logs.Entries, e => e.Exception is InvalidOperationException);
        Assert.Contains(why, logged.Exception!.Message, StringComparison.Ordinal);
        Assert.Contains(result.Error.Trace!, logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_kind_of_the_apps_own_inserted_from_a_handler_is_refused_by_Postgres()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PingLater(acme, Refuse: false), ada, Ct);

        // The app's role enqueues Levee's envelopes alone, each naming who enqueued it: a kind the worker can't hold to its caller isn't one.
        Assert.False(result.IsSuccess);
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where kind = 'probe_ping' and args->>'tenant' = $1", acme));
    }

    [Fact]
    public async Task An_adapter_flushes_to_read_its_own_writes_and_only_the_dispatcher_commits()
    {
        using var host = Build();
        var (acme, ada) = NewTenant();

        var read = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new FlushThenRead(acme), ada, Ct);
        using var outside = host.Services.CreateScope();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => outside.ServiceProvider.GetRequiredService<IFlush>().FlushAsync(Ct));

        Assert.Equal(1, read.Value);
        Assert.Contains("outside an operation", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_with_secret_inputs_is_sealed_at_rest()
    {
        using var host = Build(seal: true);
        var (acme, ada) = NewTenant();
        // A sealed job's tenant isn't readable, and other tests seal jobs into the same table: this one's is the one it adds.
        const string Sealed = "select count(*) from oxbow_job where kind = 'levee_operation_sealed' and args #>> '{}' like 'oxbow:enc:%' and args::text not like '%1234%'";
        var before = await postgres.CountAsync(Sealed);

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new EnqueueUnfit(acme, Unfit.Secret), ada, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(before + 1, await postgres.CountAsync(Sealed));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where kind like 'levee_operation%' and args::text like '%1234%'"));
    }

    [Fact]
    public async Task A_value_object_secret_input_reaches_its_handler_through_a_sealed_job_and_is_kept_nowhere()
    {
        using var host = Build(work: true, seal: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        var later = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new PullCreditLater(acme, TaxId.Parse("123-45-6789")), ada, "pull-1", Ct);

        Assert.True(later.IsSuccess);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!PullCreditHandler.Read.ContainsKey(acme) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal("123456789", PullCreditHandler.Read[acme]);
        await host.StopAsync(Ct);
        Assert.Equal(2, await postgres.CountAsync(
            "select count(*) from levee_audit where scope = $1 and input->>'taxId' = '[secret]' and input::text not like '%6789%'", acme));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from oxbow_job where args::text like '%6789%'"));
        // The key's hash is the input's with the secret as its marker, never a digest of the tax id.
        var kept = await postgres.TextAsync("select encode(input_hash, 'hex') from levee_idempotency where scope = $1 and key = 'pull-1'", acme);
        var unsecret = LeveeJson.WithoutSecrets(new PullCreditLater(acme, TaxId.Parse("111-22-3333")), typeof(PullCreditLater))!.Value;
        Assert.Equal(Convert.ToHexStringLower(Dispatcher.Hash(new WorkScope(acme, false), unsecret, byValue: true)), kept);
    }

    [Fact]
    public async Task A_job_runs_through_the_pipeline_for_whoever_enqueued_it()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, ada) = NewTenant();

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNoteLater(acme, "milk"), ada, Ct);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where tenant = $1", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'notes.create' and subject = $2", acme, ada.Subject));
        Assert.Contains(ada.Subject, RestoreMembers.Restored);
        await host.StopAsync(Ct);
    }

    [Fact]
    public void A_client_reads_the_contract_from_Contracts_alone()
    {
        var create = Sample.Contracts.LeveeCatalog.Catalog.Find(typeof(CreateNote))!;

        Assert.Equal(("notes.create", Idempotency.Conflicts), (create.Name, create.Idempotency));
        Assert.Equal(["note.empty", "note.banned"], create.Errors);
    }

    [Fact]
    public async Task A_caller_scoped_job_runs_in_the_scope_its_enqueuer_carried()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var key = new ApiKey($"key_1@{acme}", acme);

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "milk"), key, Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from notes where tenant = $1", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from notes where tenant = $1 and text = 'milk'", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_jobs_record_says_its_enqueuer_was_established_by_a_key_and_that_it_came_by_job()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "keyed"), new ApiKey($"key_2@{acme}", acme), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from levee_audit where scope = $1 and operation = 'probe.note_mine'", acme) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        // The job runs as a JobPrincipal, which carries no credential of its own: what's recorded is how its enqueuer was established.
        Assert.Equal("api_key/job", await postgres.TextAsync(
            "select credential || '/' || entry from levee_audit where scope = $1 and operation = 'probe.note_mine'", acme));
        Assert.Equal("api_key/app", await postgres.TextAsync(
            "select credential || '/' || entry from levee_audit where scope = $1 and operation = 'probe.note_mine_later'", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_whose_caller_is_restored_elsewhere_is_cancelled_not_moved()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var subject = $"moved_1@{acme}";

        var sent = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new NoteMineLater(Guid.CreateVersion7(), "milk"), new ApiKey(subject, acme), Ct);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await postgres.CountAsync("select count(*) from oxbow_job where state = 'cancelled' and args::text like '%' || $1 || '%'", subject) == 0
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync("select count(*) from oxbow_job where state = 'cancelled' and args::text like '%' || $1 || '%'", subject));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from notes where text = 'milk' and tenant in ($1, 'elsewhere')", acme));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_job_waits_as_long_as_its_failure_says()
    {
        using var host = Build(work: true);
        await host.StartAsync(Ct);
        var (acme, _) = NewTenant();
        var started = DateTimeOffset.UtcNow;

        await host.Services.GetRequiredService<Dispatcher>().SendAsync(new VendorBusyLater(), new ApiKey($"key_2@{acme}", acme), Ct);

        var deadline = DateTime.UtcNow.AddSeconds(30);
        const string Waiting = "select count(*) from oxbow_job where kind = 'levee_operation' and args->>'operation' = 'probe.vendor_busy' and args->>'scope' = $1 and state = 'retryable' and scheduled_at > $2";
        while (await postgres.CountAsync(Waiting, acme, started.AddMinutes(9)) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
        Assert.Equal(1, await postgres.CountAsync(Waiting, acme, started.AddMinutes(9)));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_table_is_reachable_by_the_app_only_once_row_level_security_holds_it()
    {
        // After the grants, as a later migration would add it: in public, and in a schema of its own.
        await postgres.ExecuteAsync("""
            create table plain_rows (id uuid primary key, tenant text not null);
            create schema reporting;
            create table reporting.totals (id uuid primary key, tenant text not null);
            """);
        try
        {
            await using var connection = new NpgsqlConnection(postgres.App);
            await connection.OpenAsync(Ct);
            async Task<string?> Read(string table)
            {
                await using var read = new NpgsqlCommand($"select count(*) from {table}", connection);
                try
                {
                    await read.ExecuteScalarAsync(Ct);
                    return null;
                }
                catch (PostgresException e)
                {
                    return e.SqlState;
                }
            }

            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Read("plain_rows"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Read("reporting.totals"));

            await postgres.ExecuteAsync(LeveeSchema.Isolation("plain_rows", "tenant") + LeveeSchema.Isolation("reporting.totals", "tenant"));

            Assert.Null(await Read("plain_rows"));
            Assert.Null(await Read("reporting.totals"));
        }
        finally
        {
            await postgres.ExecuteAsync("drop table plain_rows; drop schema reporting cascade;");
        }
    }

    [Fact]
    public async Task The_migration_history_is_the_owners_alone()
    {
        await postgres.ExecuteAsync("""create table if not exists "__EFMigrationsHistory" ("MigrationId" text primary key, "ProductVersion" text not null);"""
            + PostgresFixture.Grants);
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var forge = new NpgsqlCommand("""insert into "__EFMigrationsHistory" values ('20990101000000_Forged', '10.0.0')""", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => forge.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task The_app_role_writes_the_audit_only_through_Levee()
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var forge = new NpgsqlCommand(
            "insert into levee_audit (id, at, scope, subject, operation, input) values (gen_random_uuid(), now(), null, 'someone-else', 'x', '{}')", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => forge.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task The_apps_context_runs_nothing_outside_an_operation()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        var (tenant, _) = NewTenant();
        var now = TimeProvider.System.GetUtcNow();

        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        // Two rows: EF wraps them in a transaction of its own, which isn't an operation's.
        db.Set<Note>().AddRange(Note.Create(Guid.CreateVersion7(now), tenant, Sample.Domain.NoteText.From("one").Value, now), Note.Create(Guid.CreateVersion7(now), tenant, Sample.Domain.NoteText.From("two").Value, now));
        var saved = await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(Ct));
        db.ChangeTracker.Clear();

        Assert.Contains("outside an operation's unit of work", raw.Message, StringComparison.Ordinal);
        Assert.Contains("outside an operation's unit of work", saved.ToString(), StringComparison.Ordinal);
        using (LeveeOwner.Run())
        {
            using (LeveeOwner.Run())
            {
            }
            // The guard steps aside for owner work, an inner Run's end included; the role and row-level security still hold it.
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));
        Assert.True(await db.Database.CanConnectAsync(Ct));
    }

    [Fact]
    public async Task A_transaction_an_operation_finished_lets_nothing_through_after_it()
    {
        // One pooled connection: Npgsql hands a connection's transaction object to its next transaction, so the operation's vouches for nothing after it.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.App) { MaxPoolSize = 1 }.ConnectionString));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // Oxbow's tables are in the fixture's database: without it, the isolation check rightly finds them unprotected.
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();
        var (tenant, ada) = NewTenant();
        var now = TimeProvider.System.GetUtcNow();
        Assert.True((await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(now), tenant, "inside"), ada, Ct)).IsSuccess);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();
        await using var own = await db.Database.BeginTransactionAsync(Ct);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes", Ct));

        Assert.Contains("outside an operation's unit of work", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_context_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddDbContext<SideDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SideDbContext is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    private sealed class SideDbContext(DbContextOptions<SideDbContext> options) : DbContext(options);

    [Theory]
    [InlineData("own role", null)]
    [InlineData("app role", "IdentityDb connects as app, the app's own role")]
    [InlineData("app entity", "maps Ledger, the app's own (its assembly is built with Levee)")]
    [InlineData("foreign entity", "maps ClientRow, which isn't OpenIddict's")]
    [InlineData("plain AddDbContext", "IdentityDb is a DbContext besides SampleDbContext")]
    [InlineData("interface", "IdentityDb is a DbContext besides SampleDbContext")]
    [InlineData("keyed", "IdentityDb is a DbContext besides SampleDbContext")]
    public async Task A_separate_store_is_registered_one_way_and_connects_as_a_role_of_its_own(string how, string? refusal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        // The fixture's owner stands in for the identity store's own role.
        switch (how)
        {
            case "own role":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "app role":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.App));
                break;
            case "app entity":
                builder.Services.AddLeveeSeparateContext<OwnNamedDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "foreign entity":
                builder.Services.AddLeveeSeparateContext<ForeignDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "plain AddDbContext":
                builder.Services.AddDbContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                break;
            case "interface":
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                builder.Services.AddScoped<IIdentityStore, IdentityDb>();
                break;
            default:
                builder.Services.AddLeveeSeparateContext<IdentityDb>(o => o.UseNpgsql(postgres.Owner));
                builder.Services.AddKeyedScoped<IdentityDb>("other");
                break;
        }
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // The fixture's database has Oxbow's queue, which start refuses unless the Host registers Oxbow.
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        if (refusal is null)
        {
            await host.StartAsync(Ct);
            await host.StopAsync(Ct);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));
            Assert.Contains(refusal, refused.Message, StringComparison.Ordinal);
        }
    }

    private interface IIdentityStore;

    // Levee.IdentityStandIn stands in for a library built without Levee, as OpenIddict is.
    [SeparateContext("Levee.IdentityStandIn")]
    private sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options), IIdentityStore
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Levee.IdentityStandIn.ClientRow>(e => e.ToTable("clients", "identity"));
    }

    // The app's own assembly named as the library: an assembly built with Levee is the app's, whatever the attribute says.
    [SeparateContext("Levee.IntegrationTests")]
    private sealed class OwnNamedDb(DbContextOptions<OwnNamedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ledger>(e => e.ToTable("clients", "identity"));
    }

    // Another library's entity: not OpenIddict's, and not the app's either.
    [SeparateContext("OpenIddict")]
    private sealed class ForeignDb(DbContextOptions<ForeignDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Levee.IdentityStandIn.ClientRow>(e => e.ToTable("clients", "identity"));
    }

    [Fact]
    public async Task A_second_context_configured_on_its_own_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<ReportsDb>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("ReportsDb is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    private sealed class ReportsDb : DbContext, IReportsDb;

    private interface IReportsDb;

    [Fact]
    public async Task A_second_context_behind_an_interface_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddScoped<IReportsDb, ReportsDb>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("ReportsDb is a DbContext besides SampleDbContext", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_table_the_context_maps_without_a_policy_fails_closed_until_it_has_one()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("create table ledger (id uuid primary key, tenant text not null)", owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<LedgerDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<LedgerDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        async Task Begin()
        {
            await using var scope = host.Services.CreateAsyncScope();
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(Begin);
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var isolate = new NpgsqlCommand(LeveeSchema.Isolation("ledger", "tenant"), owner);
            await isolate.ExecuteNonQueryAsync(Ct);
        }
        await Begin();

        Assert.Contains("ledger: no forced row-level security with a policy", refused.Message, StringComparison.Ordinal);
    }

    private sealed record Ledger(Guid Id, string Tenant);

    [Fact]
    public async Task A_table_reached_by_any_mapping_is_checked()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create table split_main (id uuid primary key, tenant text not null);
                create table split_detail (id uuid primary key, note text);
                create table viewed (id uuid primary key, tenant text not null);
                create view viewed_v as select * from viewed;
                create view viewed_invoker_v with (security_invoker = true) as select * from viewed;
                grant select on viewed_v, viewed_invoker_v to app;
                create schema by_path;
                grant usage on schema by_path to app;
                create table by_path.found_by_path (id uuid primary key, tenant text not null);
                grant select on by_path.found_by_path to app;
                """ + LeveeSchema.Isolation("split_main", "tenant") + LeveeSchema.Isolation("viewed", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            Assert.Contains("split_detail", await Refusal<SplitDb>(postgres.App), StringComparison.Ordinal);
            // The fixture's owner is a superuser, as a container's is: a plain view reads every row.
            Assert.Contains("viewed_v: a view that reads with its owner's rights", await Refusal<ViewedDb>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("found_by_path", await Refusal<PathDb>(new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = "by_path,public" }.ConnectionString), StringComparison.Ordinal);
            await postgres.ExecuteAsync("drop table split_detail; drop view viewed_v; drop schema by_path cascade;");
            Assert.Null(await RefusalOrNull<InvokerViewedDb>(postgres.App));
        }
        finally
        {
            // What's left unprotected would fail every other context's check, as it would an app's.
            await postgres.ExecuteAsync("drop table if exists split_detail; drop view if exists viewed_v; drop schema if exists by_path cascade;");
        }
    }

    [Fact]
    public async Task A_table_the_app_role_reaches_is_checked_though_no_context_maps_it()
    {
        // Raw SQL reaches it by name: its rows are as open as a mapped table's would be.
        await postgres.ExecuteAsync("create table unmapped_rows (id uuid primary key, tenant text not null); grant select on unmapped_rows to app;");
        try
        {
            Assert.Contains("unmapped_rows: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table unmapped_rows;");
        }
    }

    [Fact]
    public async Task A_table_the_app_role_reaches_off_its_search_path_is_checked()
    {
        // Schema-qualified SQL reaches it whatever the search path says.
        await postgres.ExecuteAsync("create schema off_path; grant usage on schema off_path to app; create table off_path.rows (id uuid primary key, tenant text not null); grant select on off_path.rows to app;");
        try
        {
            Assert.Contains("off_path.rows: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop schema off_path cascade;");
        }
    }

    [Fact]
    public async Task A_role_row_level_security_doesnt_bind_is_refused()
    {
        // The fixture's owner is a superuser, as a container's default user is.
        Assert.Contains("is a superuser", await Refusal<MapsNothingDb>(postgres.Owner), StringComparison.Ordinal);

        await postgres.ExecuteAsync("create table owned_rows (id uuid primary key, tenant text not null);" + LeveeSchema.Isolation("owned_rows", "tenant")
            + "alter table owned_rows owner to app;");
        try
        {
            Assert.Contains("owns owned_rows", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table owned_rows;");
        }
    }

    [Fact]
    public async Task A_refused_grants_script_changes_nothing()
    {
        await postgres.ExecuteAsync("create role atomic_candidate; create role atomic_group; grant atomic_group to atomic_candidate;");

        // Run as one statement by its own design, whatever the client's autocommit.
        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants("atomic_candidate")));

        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from information_schema.role_table_grants where grantee = 'atomic_candidate'"));
    }

    [Fact]
    public async Task Grants_and_the_jobs_beside_them_hold_together_and_leave_a_callers_transaction_its_own()
    {
        await postgres.ExecuteAsync("create role together_candidate;");

        // Oxbow's half fails: Levee's half is undone with it.
        await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(
            LeveeSchema.Grants("together_candidate", "public", then: "grant select on no_such_queue to together_candidate;")));
        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));

        // Inside a caller's transaction it commits nothing of its own: the caller's rollback undoes it.
        await postgres.ExecuteAsync("begin; create table together_marker (id int);" + LeveeSchema.Grants("together_candidate", "public", then: null) + "rollback;");
        Assert.Equal("app", await postgres.TextAsync("select public.levee_runtime()"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from pg_class where relname = 'together_marker'"));
    }

    [Theory]
    [InlineData("reach_group")]
    [InlineData("pg_read_all_data")]
    public async Task Grants_fail_on_a_role_the_runtime_role_belongs_to(string group)
    {
        var app = $"reach_member_{group}";
        await postgres.ExecuteAsync($"create role {app};" + (group == "reach_group" ? "create role reach_group;" : "") + $"grant {group} to {app};");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants(app)));

        Assert.Contains($"belongs to {group}", refused.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("insert on reach_public.levee_audit", "reach_public.levee_audit", 0)]
    [InlineData("truncate on reach_public.held", "reach_public.held", 0)]
    [InlineData("references (id) on reach_public.held", "reach_public.held", 0)]
    [InlineData("maintain on reach_public.held", "reach_public.held", 170000)]
    public async Task Grants_fail_on_what_the_role_reaches_through_public_beyond_what_its_tables_allow(string privilege, string named, int since)
    {
        if (await postgres.CountAsync("select current_setting('server_version_num')::bigint") < since)
        {
            Assert.Skip($"{privilege.Split(' ')[0]} is a privilege from Postgres {since / 10000}.");
        }
        var app = "reach_public_" + privilege.Split(' ')[0];
        await postgres.ExecuteAsync($"create schema if not exists reach_public; create role {app};");
        if (await postgres.CountAsync("select count(*) from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = 'reach_public' and p.proname = 'levee_scope'") == 0)
        {
            await postgres.ExecuteAsync(LeveeSchema.Create("reach_public") + "create table reach_public.held (id int, tenant text);"
                + LeveeSchema.Isolation("reach_public.held", "tenant", schema: "reach_public"));
        }
        await postgres.ExecuteAsync($"grant {privilege} to public;");
        try
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Grants(app, "reach_public")));

            Assert.Contains(named, refused.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync($"revoke {privilege} from public;");
        }
    }

    [Fact]
    public async Task A_table_named_like_oxbows_is_checked_as_the_apps()
    {
        await postgres.ExecuteAsync("create table oxbow_notes (id uuid primary key, tenant text not null); grant select on oxbow_notes to app;");
        try
        {
            Assert.Contains("oxbow_notes: no forced row-level security", await Refusal<MapsNothingDb>(postgres.App), StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oxbow_notes;");
        }
    }

    private sealed class MapsNothingDb(DbContextOptions<MapsNothingDb> options) : DbContext(options);

    [Fact]
    public async Task Oxbows_tables_without_AddLeveeOxbow_are_refused_with_registering_it_as_the_fix()
    {
        var refused = await Refusal<NoOxbowDb>(postgres.App, oxbow: false);

        Assert.Contains("Oxbow's tables are installed but the app doesn't register Oxbow", refused, StringComparison.Ordinal);
        Assert.Contains("oxbow_job: no forced row-level security", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: register it where the app composes, services.AddLeveeOxbow(jobs) (Levee.Oxbow, on the jobs role's data source), or drop Oxbow's tables", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("EnableScopeIsolation", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_table_beside_unregistered_oxbow_still_gets_isolate_or_share()
    {
        await postgres.ExecuteAsync("create table oxbow_jobs_mine (id uuid primary key, tenant text not null); grant select on oxbow_jobs_mine to app;");
        try
        {
            var refused = await Refusal<NoOxbowBesideAppDb>(postgres.App, oxbow: false);
            var (apps, oxbows) = (refused[..refused.IndexOf("Oxbow's tables", StringComparison.Ordinal)], refused[refused.IndexOf("Oxbow's tables", StringComparison.Ordinal)..]);

            // Oxbow's by name, not by prefix: a table merely named like its own is the app's to isolate.
            Assert.Contains("oxbow_jobs_mine: no forced row-level security", apps, StringComparison.Ordinal);
            Assert.Contains("EnableScopeIsolation(table, column)", apps, StringComparison.Ordinal);
            Assert.DoesNotContain("oxbow_job:", apps, StringComparison.Ordinal);
            Assert.Contains("oxbow_job: no forced row-level security", oxbows, StringComparison.Ordinal);
            Assert.DoesNotContain("oxbow_jobs_mine", oxbows, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("drop table oxbow_jobs_mine;");
        }
    }

    [Fact]
    public async Task Default_named_oxbow_tables_beside_an_oxbow_registered_elsewhere_get_isolate_or_share()
    {
        // Registered under another prefix, Oxbow is registered: "doesn't register Oxbow" would be false.
        var refused = await Refusal<OxbowElsewhereDb>(postgres.App, configure: o => o.TablePrefix = "elsewhere_");

        Assert.Contains("oxbow_job: no forced row-level security", refused, StringComparison.Ordinal);
        Assert.Contains("EnableScopeIsolation(table, column)", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("doesn't register Oxbow", refused, StringComparison.Ordinal);
    }

    private sealed class OxbowElsewhereDb(DbContextOptions<OxbowElsewhereDb> options) : DbContext(options);

    [Fact]
    public void The_tables_named_as_unregistered_oxbows_are_the_ones_its_schema_installs()
    {
        var services = new ServiceCollection();
        services.AddLeveeOxbow(postgres.JobsSource);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(UnregisteredOxbow.Tables.Order(StringComparer.Ordinal), provider.GetRequiredService<OwnedRelations>().Names.Order(StringComparer.Ordinal));
    }

    private sealed class NoOxbowDb(DbContextOptions<NoOxbowDb> options) : DbContext(options);

    private sealed class NoOxbowBesideAppDb(DbContextOptions<NoOxbowBesideAppDb> options) : DbContext(options);

    [Fact]
    public async Task A_view_is_judged_by_what_it_reads_down_to_the_tables()
    {
        // An owner that is neither a superuser nor bypasses row-level security: the shape production should have.
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create role reader_owner nologin nosuperuser nobypassrls;
                create table raw_rows (id uuid primary key, tenant text not null);
                create table hidden_rows (id uuid primary key, tenant text not null);
                create table held_rows (id uuid primary key, tenant text not null);
                create table loose_rows (id uuid primary key, tenant text not null);
                alter table loose_rows enable row level security;
                create view over_hidden with (security_invoker = true) as select * from hidden_rows;
                create view over_held with (security_invoker = on) as select * from held_rows;
                create materialized view frozen_rows as select * from held_rows;
                create view over_loose as select * from loose_rows;
                alter table loose_rows owner to reader_owner;
                alter view over_loose owner to reader_owner;
                grant select on raw_rows, hidden_rows, held_rows, loose_rows, over_hidden, over_held, frozen_rows, over_loose to app;
                """ + LeveeSchema.Isolation("held_rows", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            Assert.Contains("raw_rows: no forced row-level security", await Refusal<ReadsRawRows>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("hidden_rows: no forced row-level security", await Refusal<ReadsOverHidden>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("frozen_rows: a materialized view", await Refusal<ReadsFrozen>(postgres.App), StringComparison.Ordinal);
            Assert.Contains("loose_rows: no forced row-level security", await Refusal<ReadsOverLoose>(postgres.App), StringComparison.Ordinal);
            await postgres.ExecuteAsync("drop view over_loose, over_hidden; drop materialized view frozen_rows; drop table raw_rows, hidden_rows, loose_rows;");
            Assert.Null(await RefusalOrNull<ReadsOverHeld>(postgres.App));
        }
        finally
        {
            await postgres.ExecuteAsync("""
                drop view if exists over_loose, over_hidden; drop materialized view if exists frozen_rows;
                drop table if exists raw_rows, hidden_rows, loose_rows;
                """);
        }
    }

    [Fact]
    public async Task Each_target_a_context_reaches_is_checked_on_its_own()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("""
                create schema target_a; create schema target_b;
                grant usage on schema target_a, target_b to app;
                create table target_a.things (id uuid primary key, tenant text not null);
                grant select on target_a.things to app;
                """ + LeveeSchema.Isolation("target_a.things", "tenant"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        string On(string schema) => new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = schema }.ConnectionString;

        // The same context type, checked once against target_a, then sent to target_b by its options.
        Assert.Null(await RefusalOrNull<ThingsDb>(On("target_a")));
        Assert.Contains("things: doesn't exist yet", await Refusal<ThingsDb>(On("target_b")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Isolation_holds_on_a_table_and_column_named_as_EF_maps_them()
    {
        await postgres.ExecuteAsync("""
            create table "Tickets" ("Id" uuid primary key, "TeamId" text not null);
            create schema "Support";
            create table "Support"."Tickets" ("Id" uuid primary key, "TeamId" text not null);
            create table tickets (id uuid primary key, team_id text not null);
            """ + LeveeSchema.Isolation("Tickets", "TeamId") + LeveeSchema.Isolation("Support.Tickets", "TeamId")
            + LeveeSchema.Isolation("tickets", "team_id"));
        try
        {
            foreach (var (table, column) in new[] { ("\"Tickets\"", "\"TeamId\""), ("\"Support\".\"Tickets\"", "\"TeamId\""), ("tickets", "team_id") })
            {
                await AsAppAsync("acme", $"insert into {table} values (gen_random_uuid(), 'acme')");
                var outside = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("acme", $"insert into {table} values (gen_random_uuid(), 'globex')"));
                Assert.Contains("row-level security", outside.MessageText, StringComparison.Ordinal);
                Assert.Equal(1L, await AsAppAsync("acme", $"select count(*) from {table} where {column} = 'acme'"));
                Assert.Equal(0L, await AsAppAsync("globex", $"select count(*) from {table}"));
            }
            // The start check finds each one's policy, however it's named.
            Assert.Null(await RefusalOrNull<TicketsDb>(postgres.App));
            Assert.Null(await RefusalOrNull<SupportTicketsDb>(postgres.App));
            Assert.Null(await RefusalOrNull<SnakeTicketsDb>(postgres.App));
        }
        finally
        {
            await postgres.ExecuteAsync("""drop table "Tickets", tickets; drop schema "Support" cascade;""");
        }
    }

    [Fact]
    public async Task A_shared_append_only_table_named_as_EF_maps_it_holds()
    {
        await postgres.ExecuteAsync("""create table "PriceLists" ("Id" uuid primary key, "Name" text not null);"""
            + LeveeSchema.Shared("PriceLists") + LeveeSchema.AppendOnly("PriceLists"));
        try
        {
            await AsAppAsync("", """insert into "PriceLists" values (gen_random_uuid(), 'standard')""", platform: true);
            Assert.Equal(1L, await AsAppAsync("acme", """select count(*) from "PriceLists" """));
            await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("acme", """insert into "PriceLists" values (gen_random_uuid(), 'mine')"""));
            var changed = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync("", """update "PriceLists" set "Name" = 'other'""", platform: true));
            Assert.Contains("PriceLists is append-only", changed.MessageText, StringComparison.Ordinal);
        }
        finally
        {
            await postgres.ExecuteAsync("""drop table "PriceLists";""");
        }
    }

    [Theory]
    [InlineData("tick\"ets", "team_id")]
    [InlineData("a.b.c", "team_id")]
    [InlineData("tickets; drop table x", "team_id")]
    [InlineData("tickets", "team id")]
    [InlineData("tickets", "\"TeamId\"")]
    [InlineData("", "team_id")]
    [InlineData("Tickets\n", "team_id")]
    [InlineData("tickets", "TeamId\n")]
    public void A_name_Levee_cant_quote_is_refused(string table, string column)
    {
        var refused = Assert.Throws<ArgumentException>(() => LeveeSchema.Isolation(table, column));
        Assert.Contains("Fix: pass the name as the model maps it", refused.Message, StringComparison.Ordinal);
        if (column == "team_id")
        {
            Assert.Throws<ArgumentException>(() => LeveeSchema.Shared(table));
            Assert.Throws<ArgumentException>(() => LeveeSchema.AppendOnly(table));
        }
    }

    /// <summary>One statement as the app's role, in a transaction of the given scope.</summary>
    private async Task<object?> AsAppAsync(string scope, string sql, bool platform = false)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var transaction = await app.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("select set_config('levee.scope', $1, true), set_config('levee.platform', $2, true)", app, transaction))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = scope });
            set.Parameters.Add(new NpgsqlParameter { Value = platform ? "on" : "" });
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var command = new NpgsqlCommand(sql, app, transaction);
        var result = await command.ExecuteScalarAsync(Ct);
        await transaction.CommitAsync(Ct);
        return result;
    }

    private sealed record Ticket(Guid Id, string TeamId);

    private sealed class TicketsDb(DbContextOptions<TicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ticket>().ToTable("Tickets");
    }

    private sealed class SupportTicketsDb(DbContextOptions<SupportTicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Ticket>().ToTable("Tickets", "Support");
    }

    private sealed class SnakeTicketsDb(DbContextOptions<SnakeTicketsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ticket>(e =>
            {
                e.ToTable("tickets");
                e.Property(w => w.Id).HasColumnName("id");
                e.Property(w => w.TeamId).HasColumnName("team_id");
            });
    }

    [Fact]
    public async Task A_database_start_cant_reach_fails_the_hosts_start()
    {
        var nowhere = new NpgsqlConnectionStringBuilder(postgres.App) { Host = "127.0.0.1", Port = 1, Timeout = 2 }.ConnectionString;

        var refused = await Refusal<MapsNothingDb>(nowhere, oxbow: false);

        Assert.Contains("MapsNothingDb's database couldn't be checked as the Host started", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: start the Host once its database is reachable and migrated", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_doesnt_start_on_what_another_host_in_the_process_passed()
    {
        // Oxbow's tables are left to the Host that registers Oxbow: the same model and database passed by one is the other's to check.
        Assert.Null(await RefusalOrNull<MapsNothingDb>(postgres.App));

        Assert.Contains("Oxbow's tables are installed but the app doesn't register Oxbow", await Refusal<MapsNothingDb>(postgres.App, oxbow: false),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Targets_whose_names_would_join_alike_are_checked_each_on_its_own()
    {
        // ("app", "x:a,public") and ("app:x", "a,public") join alike with ':' between them; the second bypasses row-level security.
        await postgres.ExecuteAsync("""create role "app:x" login password 'x' bypassrls; grant app to "app:x";""");
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddScoped<ChosenSchema>();
        builder.Services.AddDbContext<MapsNothingDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<ChosenSchema>().Name == "per_call_a"
            ? new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = "x:a,public" }.ConnectionString
            : new NpgsqlConnectionStringBuilder(postgres.App) { Username = "app:x", Password = "x", SearchPath = "a,public" }.ConnectionString));
        builder.Services.AddLeveePostgres<MapsNothingDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ChosenSchema>().Name = "colliding";
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        });
        await host.StopAsync(Ct);

        Assert.Contains("app:x bypasses row-level security", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_target_chosen_per_call_is_checked_by_its_first_operation_after_the_host_started()
    {
        await postgres.ExecuteAsync("""
            create schema per_call_a; create schema per_call_b;
            grant usage on schema per_call_a, per_call_b to app;
            create table per_call_a.things (id uuid primary key, tenant text not null);
            grant select on per_call_a.things to app;
            """ + LeveeSchema.Isolation("per_call_a.things", "tenant"));
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddScoped<ChosenSchema>();
        builder.Services.AddDbContext<ThingsDb>((sp, o) => o.UseNpgsql(
            new NpgsqlConnectionStringBuilder(postgres.App) { SearchPath = sp.GetRequiredService<ChosenSchema>().Name }.ConnectionString));
        builder.Services.AddLeveePostgres<ThingsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();

        // Start reaches per_call_a, the connection's own; per_call_b only a call chooses, so its first operation checks it.
        await host.StartAsync(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ChosenSchema>().Name = "per_call_b";
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var unit = await scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>().BeginAsync(new WorkScope("acme", ReadOnly: true), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
        });
        await host.StopAsync(Ct);

        Assert.Contains("things: doesn't exist yet", refused.Message, StringComparison.Ordinal);
    }

    private sealed class ChosenSchema
    {
        public string Name { get; set; } = "per_call_a";
    }

    [Fact]
    public async Task A_second_server_with_the_same_names_is_checked_on_its_own()
    {
        const string Table = "create table twin_things (id uuid primary key, tenant text not null);";
        await postgres.ExecuteAsync(Table + LeveeSchema.Isolation("twin_things", "tenant") + "grant select on twin_things to app;");
        using var tls = PostgresTls.Make();
        await using var twin = tls.Serve(new Testcontainers.PostgreSql.PostgreSqlBuilder(Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine")).Build();
        await twin.StartAsync(Ct);
        await using (var owner = new NpgsqlConnection(tls.Verified(twin.GetConnectionString())))
        {
            await owner.OpenAsync(Ct);
            // The same database, role and search path as the fixture's; the table without its policy.
            await using var create = new NpgsqlCommand("create role app login password 'app' nosuperuser nobypassrls;" + LeveeSchema.Sql + Table
                + LeveeSchema.Grants("app"), owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var twinApp = new NpgsqlConnectionStringBuilder(tls.Verified(twin.GetConnectionString())) { Username = "app", Password = "app" }.ConnectionString;

        Assert.Null(await RefusalOrNull<TwinDb>(postgres.App));
        Assert.Contains("twin_things: no forced row-level security", await Refusal<TwinDb>(twinApp), StringComparison.Ordinal);
    }

    private sealed class TwinDb(DbContextOptions<TwinDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("twin_things");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ThingsDb(DbContextOptions<ThingsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("things");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private abstract class ReadsDb(DbContextOptions options, string view) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToView(view);
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ReadsRawRows(DbContextOptions<ReadsRawRows> options) : ReadsDb(options, "raw_rows");

    private sealed class ReadsOverHidden(DbContextOptions<ReadsOverHidden> options) : ReadsDb(options, "over_hidden");

    private sealed class ReadsOverHeld(DbContextOptions<ReadsOverHeld> options) : ReadsDb(options, "over_held");

    private sealed class ReadsFrozen(DbContextOptions<ReadsFrozen> options) : ReadsDb(options, "frozen_rows");

    private sealed class ReadsOverLoose(DbContextOptions<ReadsOverLoose> options) : ReadsDb(options, "over_loose");

    private async Task<string> Refusal<TContext>(string connection, bool oxbow = true, Action<OxbowOptions>? configure = null) where TContext : DbContext =>
        await RefusalOrNull<TContext>(connection, oxbow, configure) ?? throw new InvalidOperationException($"{typeof(TContext).Name} passed.");

    private async Task<string?> RefusalOrNull<TContext>(string connection, bool oxbow = true, Action<OxbowOptions>? configure = null) where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<TContext>(o => o.UseNpgsql(connection));
        // No catalog: its versioned operations name roots these contexts don't map, which start would refuse first.
        builder.Services.AddLeveePostgres<TContext>();
        // The fixture's database has Oxbow's queue, granted to the app: its tables are Oxbow's once Levee.Oxbow says so.
        if (oxbow)
        {
            builder.Services.AddLeveeOxbow(postgres.JobsSource, configure);
        }
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        using var host = builder.Build();
        // The Host's start refuses it, not its first operation.
        try
        {
            await host.StartAsync(Ct);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
        await host.StopAsync(Ct);
        return null;
    }

    private sealed class Split
    {
        public Guid Id { get; init; }
        public string Tenant { get; init; } = "";
        public string? Note { get; init; }
    }

    private sealed class SplitDb(DbContextOptions<SplitDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Split>(e =>
            {
                e.ToTable("split_main").SplitToTable("split_detail", t => t.Property(s => s.Note).HasColumnName("note"));
                e.Property(s => s.Id).HasColumnName("id");
                e.Property(s => s.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class ViewedDb(DbContextOptions<ViewedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("viewed").ToView("viewed_v");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class InvokerViewedDb(DbContextOptions<InvokerViewedDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("viewed").ToView("viewed_invoker_v");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    [Fact]
    public async Task Postgres_own_refusals_are_classified_as_they_happen()
    {
        await using (var owner = new NpgsqlConnection(postgres.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("create table plans (id uuid primary key, tenant text not null); "
                + LeveeSchema.Shared("plans") + " insert into plans values ('00000000-0000-0000-0000-000000000001', 'any');", owner);
            await create.ExecuteNonQueryAsync(Ct);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<PlansDb>(o => o.UseNpgsql(postgres.App));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<PlansDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        using var host = builder.Build();
        async Task<Error?> Refused(Func<PlansDb, IFlush, Task> work)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var factory = scope.ServiceProvider.GetRequiredService<IUnitOfWorkFactory>();
            await using var unit = await factory.BeginAsync(new WorkScope("acme", ReadOnly: false), new SystemPrincipal("test"), Unwitnessed.Instance, Ct);
            try
            {
                await work(scope.ServiceProvider.GetRequiredService<PlansDb>(), scope.ServiceProvider.GetRequiredService<IFlush>());
                return null;
            }
            catch (Exception e)
            {
                return factory.Classify(e);
            }
        }

        // A scope's write to a shared row: row-level security hides it from the update, so no row changes.
        var stale = await Refused(async (db, flush) =>
        {
            db.Update(new Ledger(Guid.Parse("00000000-0000-0000-0000-000000000001"), "mine"));
            await flush.FlushAsync(Ct);
        });
        var value = await Refused((db, _) => db.Database.ExecuteSqlRawAsync("select 'not-a-uuid'::uuid", Ct));
        var bug = await Refused((db, _) => db.Database.ExecuteSqlRawAsync("select 1/0", Ct));

        Assert.Equal(LeveeErrors.Stale, stale?.Code);
        Assert.Equal(LeveeErrors.InvalidValue, value?.Code);
        Assert.Null(bug);
    }

    private sealed class PlansDb(DbContextOptions<PlansDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("plans");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class PathDb(DbContextOptions<PathDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("found_by_path");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    private sealed class LedgerDb(DbContextOptions<LedgerDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Ledger>(e =>
            {
                e.ToTable("ledger");
                e.Property(l => l.Id).HasColumnName("id");
                e.Property(l => l.Tenant).HasColumnName("tenant");
            });
    }

    [Fact]
    public async Task A_context_the_guard_cant_reach_is_refused_at_start()
    {
        var connection = postgres.App;
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(new OwnConfiguration(connection));
        builder.Services.AddDbContext<SelfConfigured>();
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SelfConfigured>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SelfConfigured doesn't carry Levee's guard", refused.Message, StringComparison.Ordinal);
    }

    private sealed record OwnConfiguration(string Connection);

    private sealed class SelfConfigured(OwnConfiguration own) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(own.Connection);
    }

    /// <summary>A Host composed as the scaffold composes it, its connection strings what configuration gave it.</summary>
    private static IHost Composed(string postgres, string? jobs)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres));
        builder.Services.AddDbContext<SampleDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (jobs is not null)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs));
        }
        return builder.Build();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Port=5432;Username=app")]
    public async Task A_Host_whose_connection_string_is_unset_refuses_to_start_naming_the_setting_and_dev(string unset)
    {
        using var host = Composed(unset, jobs: null);

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.StartsWith("SampleDbContext has no database to connect to: its connection string is unset or names no server", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: in Development, run dotnet levee dev", refused.Message, StringComparison.Ordinal);
        Assert.Contains("elsewhere, set Postgres:Host, Postgres:Database and Postgres:Logins:app", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_whose_jobs_connection_string_is_unset_refuses_to_start_before_Oxbow_works_its_queue()
    {
        using var host = Composed(postgres.App, jobs: "");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.StartsWith("Oxbow's data source, the jobs role's, has no database to connect to", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: in Development, run dotnet levee dev", refused.Message, StringComparison.Ordinal);
        Assert.Contains("elsewhere, set Postgres:Logins:jobs", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_whose_connection_strings_are_set_starts()
    {
        using var host = Composed(postgres.App, jobs: postgres.Jobs);

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_retrying_strategy_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App, n => n.EnableRetryOnFailure()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("EnableRetryOnFailure", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_interceptor_of_EFs_transactions_is_refused_at_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App).AddInterceptors(new AfterCommit()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("AfterCommit, an interceptor of EF's transactions", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_whose_configuration_resolves_a_service_only_async_disposable_starts()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddScoped<OnlyAsyncDisposable>();
        builder.Services.AddDbContext<SampleDbContext>((services, o) =>
        {
            _ = services.GetRequiredService<OnlyAsyncDisposable>();
            o.UseNpgsql(postgres.App);
        });
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        // The fixture's database has Oxbow's queue, which start refuses unless the Host registers Oxbow.
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>A scoped service that can only be disposed asynchronously: a synchronous scope refuses to dispose it.</summary>
    private sealed class OnlyAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task An_interceptor_of_EFs_transactions_registered_in_EFs_own_services_is_refused_at_start()
    {
        // EF runs every IInterceptor its own service provider holds, as it runs those in the options; an options extension
        // is how a library puts one there.
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o =>
            ((Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsBuilderInfrastructure)o.UseNpgsql(postgres.App)).AddOrUpdateExtension(new Intercepting()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("AfterCommit, an interceptor of EF's transactions", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_on_a_provider_of_EFs_services_the_app_built_is_refused_at_start()
    {
        var ef = new ServiceCollection().AddEntityFrameworkNpgsql().BuildServiceProvider();
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddDbContext<SampleDbContext>(o => o.UseNpgsql(postgres.App).UseInternalServiceProvider(ef));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        using var host = builder.Build();

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("SampleDbContext is configured with UseInternalServiceProvider", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Puts <see cref="AfterCommit"/> in EF's own service provider, as a library's options extension would.</summary>
    private sealed class Intercepting : Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsExtension
    {
        public Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo Info => new About(this);

        public void ApplyServices(IServiceCollection services) =>
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor, AfterCommit>();

        public void Validate(Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions options)
        {
        }

        private sealed class About(Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsExtension extension)
            : Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo(extension)
        {
            public override bool IsDatabaseProvider => false;

            public override string LogFragment => "";

            public override int GetServiceProviderHashCode() => 0;

            public override bool ShouldUseSameServiceProvider(Microsoft.EntityFrameworkCore.Infrastructure.DbContextOptionsExtensionInfo other) => other is About;

            public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
            {
            }
        }
    }

    private sealed class AfterCommit : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor;

    [Fact]
    public async Task Owner_work_lasts_until_its_last_run_ends_in_any_order()
    {
        using var host = Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();

        var outer = LeveeOwner.Run();
        var inner = LeveeOwner.Run();
        outer.Dispose();
        Assert.Equal(0, await db.Database.ExecuteSqlRawAsync("delete from notes where false", Ct));
        inner.Dispose();
        inner.Dispose();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Database.ExecuteSqlRawAsync("delete from notes where false", Ct));
    }

    [Fact]
    public async Task The_audit_is_stamped_by_the_database_not_its_caller()
    {
        await using var connection = new NpgsqlConnection(postgres.App);
        await connection.OpenAsync(Ct);
        await using var backdate = new NpgsqlCommand(
            "select levee_audit_write(gen_random_uuid(), '2001-01-01'::timestamptz, null, 'someone', 'x', '{}')", connection);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => backdate.ExecuteNonQueryAsync(Ct));

        Assert.Equal(PostgresErrorCodes.UndefinedFunction, refused.SqlState);
    }
}

/// <summary>Settings a hosted service takes, defaulted so every other host here composes without setting them.</summary>
[Settings("Probe:Batch")]
internal sealed record BatchSettings(int Size = 10);

internal sealed class BatchWorker(BatchSettings settings) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Delay(settings.Size, stoppingToken);
}
