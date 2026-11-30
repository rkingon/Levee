using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A stream says where its handler has sent what is and follows what changes, so a reader showing what is skips up to it.</summary>
public sealed class FollowingTests
{
    [Fact]
    public async Task The_stream_says_following_after_the_opening_read_and_before_what_a_signal_brings()
    {
        var signals = Channel.CreateUnbounded<ChangeSignal>();
        await using var app = await Host(signals);
        using var http = app.GetTestClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        using var response = await http.GetAsync(new Uri("/ops/probe.follows/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var said = new List<string>();
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
        {
            said.Add(line);
            if (line == "event: following")
            {
                await signals.Writer.WriteAsync(new ChangeSignal("probe.changed", "3", null), timeout.Token);
            }
            if (line.Contains("\"number\":3", StringComparison.Ordinal))
            {
                break;
            }
        }

        var first = said.FindIndex(l => l.Contains("\"number\":1", StringComparison.Ordinal));
        var second = said.FindIndex(l => l.Contains("\"number\":2", StringComparison.Ordinal));
        var following = said.IndexOf("event: following");
        var changed = said.FindIndex(l => l.Contains("\"number\":3", StringComparison.Ordinal));
        Assert.True(first >= 0 && second > first && following > second && changed > following, string.Join(" | ", said));
        Assert.Single(said, l => l == "event: following");
    }

    [Fact]
    public async Task A_handler_that_watches_nothing_is_following_from_its_first_item()
    {
        await using var app = await Host(Channel.CreateUnbounded<ChangeSignal>());
        using var http = app.GetTestClient();

        var body = await http.GetStringAsync(new Uri("/ops/probe.ticks/events?input={\"count\":2}", UriKind.Relative), TestContext.Current.CancellationToken);

        var following = body.IndexOf("event: following", StringComparison.Ordinal);
        Assert.True(following >= 0 && following < body.IndexOf("\"number\":1", StringComparison.Ordinal), body);
    }

    [Fact]
    public async Task In_process_a_subscriptions_items_are_its_items_alone()
    {
        await using var app = await Host(Channel.CreateUnbounded<ChangeSignal>());
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();

        var opened = await dispatcher.SubscribeAsync(new Ticks(2), new Member("ada", "acme"), TestContext.Current.CancellationToken);
        var read = new List<Tick>();
        await foreach (var tick in opened.Value.WithCancellation(TestContext.Current.CancellationToken))
        {
            read.Add(tick);
        }

        Assert.Equal([new Tick(1), new Tick(2)], read);
    }

    private static async Task<WebApplication> Host(Channel<ChangeSignal> signals)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(signals)
            .AddScoped<IChangeSignals, ChannelSignals>()
            .AddLeveeOperations(builder.Configuration);
        var app = builder.Build();
        app.MapLeveeOperations(_ => new Member("ada", "acme"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    /// <summary>Signals a test writes, watched as Levee's own are: told to the subscription it's watched from.</summary>
    private sealed class ChannelSignals(Channel<ChangeSignal> signals, CurrentSubscription current) : IChangeSignals
    {
        public Task RaiseAsync(string kind, string? key, CancellationToken ct) => throw new NotSupportedException();

        public Task RaiseAsync(string kind, string? key, string scope, CancellationToken ct) => throw new NotSupportedException();

        public Task<IAsyncEnumerable<ChangeSignal>> WatchAsync(string kind, CancellationToken ct) =>
            Task.FromResult(current.Followed(signals.Reader.ReadAllAsync(ct)));
    }
}

/// <summary>Watches, reads two, then one more for each signal: the shape a subscription's handler takes.</summary>
[Operation("probe.follows", "member", Platform = true)]
public sealed record Follows : ISubscription<Tick>;

// Resolved as it runs: the other tests' hosts register no signals, and every handler is checked as they're built.
internal sealed class FollowsHandler(IServiceProvider services) : ISubscriptionHandler<Follows, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(Follows subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var changes = await services.GetRequiredService<IChangeSignals>().WatchAsync("probe.changed", ct);
        yield return new Tick(1);
        await Task.Yield();
        yield return new Tick(2);
        await foreach (var change in changes.WithCancellation(ct))
        {
            yield return new Tick(int.Parse(change.Key!, System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
