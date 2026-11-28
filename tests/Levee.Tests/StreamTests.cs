using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed class StreamTests
{
    [Fact]
    public async Task A_stream_keeps_alive_and_ends_when_its_caller_no_longer_holds()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o =>
            {
                o.SubscriptionKeepAlive = TimeSpan.FromMilliseconds(40);
                o.SubscriptionRecheck = TimeSpan.FromMilliseconds(150);
            });
        await using var app = builder.Build();
        // The key is good until the reader has seen the first item and a keepalive after it, and revoked from then: what the
        // stream says is in that order, whenever its timers fire.
        var revoked = 0;
        app.MapLeveeOperations(_ => Volatile.Read(ref revoked) == 1 ? null : new Member("ada", "acme"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var response = await http.GetAsync(new Uri("/ops/probe.forever/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        static bool First(string seen) => seen.Contains("data: {\"number\":1}", StringComparison.Ordinal);
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (line == "event: keepalive" && said.Exists(First))
            {
                Interlocked.Exchange(ref revoked, 1);
            }
        }

        var item = said.FindIndex(First);
        var kept = said.IndexOf("event: keepalive", Math.Max(item, 0));
        var ended = said.IndexOf("event: error");
        Assert.True(item >= 0 && kept > item && ended > kept, string.Join(" | ", said));
        Assert.Contains(said, l => l.Contains("\"code\":\"unauthenticated\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_that_never_runs_dry_still_ends_when_revoked()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.SubscriptionRecheck = TimeSpan.FromMilliseconds(100));
        await using var app = builder.Build();
        var checks = 0;
        app.MapLeveeOperations(_ => Interlocked.Increment(ref checks) == 1 ? new Member("ada", "acme") : null);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var response = await http.GetAsync(new Uri("/ops/probe.firehose/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        string? line;
        var ended = false;
        var read = 0;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            // A slow reader: the stream's writer waits on it while the producer fills the channel.
            if (++read % 200 == 0)
            {
                await Task.Delay(5, timeout.Token);
            }
            if (line == "event: error")
            {
                ended = true;
                break;
            }
        }

        Assert.True(ended);
    }

    [Fact]
    public async Task A_stream_ends_when_its_callers_scope_changes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.SubscriptionRecheck = TimeSpan.FromMilliseconds(100));
        await using var app = builder.Build();
        // The same key, its session switched to another tenant after the stream opened: still authorized there, not here.
        var checks = 0;
        app.MapLeveeOperations(_ => new Key("k1", Interlocked.Increment(ref checks) == 1 ? "acme" : "globex"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var body = await http.GetStringAsync(new Uri("/ops/probe.mine_stream/events", UriKind.Relative), timeout.Token);

        Assert.Contains("event: error", body, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"scope.violation\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lookup_that_fails_at_a_recheck_ends_the_stream_with_a_problem()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.SubscriptionRecheck = TimeSpan.FromMilliseconds(100));
        await using var app = builder.Build();
        var checks = 0;
        app.MapLeveeOperations(_ => Interlocked.Increment(ref checks) == 1 ? new Member("ada", "acme") : throw new TimeoutException("The identity store timed out."));
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var body = await http.GetStringAsync(new Uri("/ops/probe.forever/events", UriKind.Relative), timeout.Token);

        Assert.Contains("\"code\":\"caller.unconfirmed\"", body, StringComparison.Ordinal);
    }

    /// <summary>A principal whose scope follows a live session, as a host's might.</summary>
    private sealed record SessionKey(string Subject, Func<string> Tenant) : Principal(Subject), IScopedPrincipal
    {
        public string ScopeKey => Tenant();
    }

    [Fact]
    public async Task A_stream_keeps_the_scope_it_opened_in_though_its_principal_follows_a_session()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, SessionAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.SubscriptionRecheck = TimeSpan.FromMilliseconds(100));
        await using var app = builder.Build();
        var tenant = "acme";
        var session = new SessionKey("k1", () => tenant);
        var checks = 0;
        app.MapLeveeOperations(_ =>
        {
            if (Interlocked.Increment(ref checks) > 1)
            {
                tenant = "globex";
            }
            return session;
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var body = await http.GetStringAsync(new Uri("/ops/probe.mine_stream/events", UriKind.Relative), timeout.Token);

        Assert.Contains("\"code\":\"scope.violation\"", body, StringComparison.Ordinal);
    }

    [Refuses]
    private sealed class SessionAccess : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);
    }
}
