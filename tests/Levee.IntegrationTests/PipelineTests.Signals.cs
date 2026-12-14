using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sample.Adapters;
using Sample.Domain;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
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
    public async Task A_held_calls_signal_names_no_row_to_the_scopes_watchers()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (acme, ada) = NewTenant();
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var watch = (await dispatcher.SubscribeAsync(new WatchSignals(acme), ada, watching.Token)).Value.GetAsyncEnumerator(watching.Token);
        async Task<string> Next()
        {
            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct));
            return watch.Current;
        }
        Assert.Equal("ready", await Next());

        // A sibling agent watching the project would otherwise learn the key of a row only its holder sees.
        Assert.True((await dispatcher.SendAsync(new SignalProbe(acme, "agent-row", Refuse: false), new TenantAgent($"agent-1@{acme}", acme, "agent:1"), Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignalProbe(acme, "member-row", Refuse: false), ada, Ct)).IsSuccess);

        Assert.Equal("*", await Next());
        Assert.Equal("member-row", await Next());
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task Host_disposal_settles_a_pending_or_open_watch(bool holdConnection)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timer.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = timer.Token;
        var settings = new NpgsqlConnectionStringBuilder(postgres.App) { MaxPoolSize = 1 };
        await using var pool = NpgsqlDataSource.Create(settings.ConnectionString);
        var host = BuildOnPool(pool);
        try
        {
            var dispatcher = host.Services.GetRequiredService<Dispatcher>();
            var subscription = await dispatcher.SubscribeAsync(new ObserveReview(), new SystemPrincipal("review"), ct);
            await using var watch = subscription.Value.GetAsyncEnumerator(ct);
            await using var held = holdConnection ? await pool.OpenConnectionAsync(ct) : null;
            if (!holdConnection)
            {
                Assert.True(await watch.MoveNextAsync());
                Assert.Equal("ready", watch.Current.Kind);
            }
            var pending = watch.MoveNextAsync().AsTask();
            Assert.False(pending.IsCompleted);
            await ((IAsyncDisposable)host).DisposeAsync();
            var settled = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(1), ct)) == pending;
            if (!settled)
            {
                await timer.CancelAsync();
            }
            bool advanced = false;
            var failure = await Record.ExceptionAsync(async () => { advanced = await pending; });
            Assert.True(settled);
            Assert.False(advanced);
            if (holdConnection && failure is not null)
            {
                Assert.IsType<ObjectDisposedException>(failure.GetBaseException());
            }
            else
            {
                Assert.Null(failure);
            }
        }
        finally
        {
            await ((IAsyncDisposable)host).DisposeAsync();
        }
    }

    [Fact]
    public async Task A_platform_observer_can_distinguish_a_platform_signal_from_an_unscoped_one()
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timer.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = timer.Token;
        await using var pool = NpgsqlDataSource.Create(postgres.App);
        using var host = BuildOnPool(pool);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var identity = new SystemPrincipal("review-observer");
        await using var watch = (await dispatcher.SubscribeAsync(new ObserveReview(), identity, ct)).Value.GetAsyncEnumerator(ct);
        Assert.True(await watch.MoveNextAsync());
        Assert.Equal("ready", watch.Current.Kind);
        Assert.True((await dispatcher.SendAsync(new EmitPlatformReview(), identity, ct)).IsSuccess);
        Assert.True(await watch.MoveNextAsync());
        var platform = watch.Current;
        Assert.True((await dispatcher.SendAsync(new EmitUnscopedReview(), identity, ct)).IsSuccess);
        Assert.True(await watch.MoveNextAsync());
        Assert.Equal(new ChangeSignal("review.changed", "version", "review-tenant"), platform);
        Assert.Equal(new ChangeSignal("review.changed", "version", null), watch.Current);
    }
}
