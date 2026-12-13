using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A Host's side of dotnet levee dev's collector: on only where dev hands it one in Development, and never in the call's way.</summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class DevSinkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Collector = "http://127.0.0.1:5999/";

    private static Func<string, string?> Variables(string? collector, string? token) => name => name switch
    {
        DevShapes.CollectorVariable => collector,
        DevShapes.TokenVariable => token,
        _ => null,
    };

    private static ServiceProvider Services(Func<string, string?> variables, string? environment)
    {
        var services = new ServiceCollection();
        DevSinks.Register(services, variables, _ => environment);
        return services.BuildServiceProvider();
    }

    private static async Task<IReadOnlyList<string>> Problems(ServiceProvider services)
    {
        var problems = new List<string>();
        foreach (var check in services.GetServices<ILeveeStartCheck>())
        {
            problems.AddRange(await check.ProblemsAsync(services, Ct));
        }
        return problems;
    }

    [Fact]
    public async Task Without_the_collector_handed_there_is_no_sink_and_no_check()
    {
        await using var services = Services(Variables(null, null), "Development");

        Assert.Null(services.GetService<DevSink>());
        Assert.Empty(services.GetServices<ILeveeStartCheck>());
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task The_runs_token_is_the_Hosts_to_check_a_replay_with_only_in_development(string environment, bool handed)
    {
        await using var services = Services(Variables(Collector, "t0ken"), environment);

        Assert.Equal(handed ? "t0ken" : null, services.GetService<DevHandoff>()?.Token);
        Assert.DoesNotContain("t0ken", services.GetService<DevHandoff>()?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handed_it_in_development_the_host_has_a_sink_and_starts()
    {
        await using var services = Services(Variables(Collector, "t0ken"), "Development");

        Assert.IsType<HttpDevSink>(services.GetService<DevSink>());
        Assert.Empty(await Problems(services));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData(null)]
    public async Task Handed_it_outside_development_the_host_refuses_to_start_and_has_no_sink(string? environment)
    {
        await using var services = Services(Variables(Collector, "t0ken"), environment);

        var problem = Assert.Single(await Problems(services));
        Assert.StartsWith($"The Host is handed dotnet levee dev's collector ({Collector}) in {environment ?? "a process with no host environment"}, outside Development", problem, StringComparison.Ordinal);
        Assert.Contains("Fix: unset LEVEE_DEV_COLLECTOR and LEVEE_DEV_TOKEN", problem, StringComparison.Ordinal);
        Assert.Null(services.GetService<DevSink>());
    }

    [Theory]
    [InlineData(Collector, null, "without LEVEE_DEV_TOKEN")]
    [InlineData(null, "t0ken", "without LEVEE_DEV_COLLECTOR")]
    [InlineData("http://collector.example.com:5999/", "t0ken", "isn't http on a loopback address")]
    [InlineData("http://localhost:5999/", "t0ken", "isn't http on a loopback address")]
    [InlineData("https://127.0.0.1:5999/", "t0ken", "isn't http on a loopback address")]
    [InlineData("http://127.0.0.1:5999/elsewhere", "t0ken", "isn't http on a loopback address")]
    [InlineData("http://user@127.0.0.1:5999/", "t0ken", "isn't http on a loopback address")]
    public async Task Handed_half_of_it_or_a_collector_off_this_machine_the_host_refuses_to_start(string? collector, string? token, string why)
    {
        await using var services = Services(Variables(collector, token), "Development");

        Assert.Contains(why, Assert.Single(await Problems(services)), StringComparison.Ordinal);
        Assert.Null(services.GetService<DevSink>());
    }

    [Fact]
    public void The_check_gates_the_rest()
    {
        var services = new ServiceCollection();
        DevSinks.Register(services, Variables(Collector, "t0ken"), _ => "Development");

        Assert.True(Assert.Single(services.BuildServiceProvider().GetServices<ILeveeStartCheck>()).Gates);
    }

    [Fact]
    public void A_trace_is_written_as_the_fixture_says()
    {
        var written = JsonSerializer.SerializeToNode(Fixtures.Trace, DevJson.Wire);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dev", "trace.v1.json"))), written), written!.ToJsonString());
    }

    [Fact]
    public void A_send_is_written_as_the_fixture_says()
    {
        var written = JsonSerializer.SerializeToNode(Fixtures.Send, DevJson.Wire);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dev", "send.v1.json"))), written), written!.ToJsonString());
    }

    /// <summary>A stand-in for the collector: what it was sent, by route, and its bearer.</summary>
    private sealed class Received : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Received(WebApplication app) => _app = app;

        public ConcurrentQueue<(string Path, string? Authorization, JsonArray Body)> Posts { get; } = new();

        public Uri Url { get; private set; } = null!;

        public static async Task<Received> StartAsync(int status = StatusCodes.Status202Accepted)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var received = new Received(app);
            app.Run(async http =>
            {
                var body = (JsonArray)(await JsonNode.ParseAsync(http.Request.Body))!;
                received.Posts.Enqueue((http.Request.Path, http.Request.Headers.Authorization.ToString(), body));
                http.Response.StatusCode = status;
            });
            await app.StartAsync();
            received.Url = new Uri(new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()), "/");
            return received;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            await Task.Delay(50, Ct);
        }
        Assert.True(done());
    }

    [Fact]
    public async Task What_it_is_offered_reaches_the_collector_with_the_bearer()
    {
        await using var collector = await Received.StartAsync();
        await using var sink = new HttpDevSink(collector.Url, "t0ken");

        sink.Offer(Fixtures.Trace);
        sink.Offer(Fixtures.Send);

        await Until(() => collector.Posts.Sum(p => p.Body.Count) == 2);
        Assert.All(collector.Posts, p => Assert.Equal("Bearer t0ken", p.Authorization));
        Assert.Equal(Fixtures.Trace.CallId, collector.Posts.Single(p => p.Path == DevShapes.TracesIngest).Body[0]!["callId"]!.GetValue<string>());
        Assert.Equal(Fixtures.Send.Id, collector.Posts.Single(p => p.Path == DevShapes.SendsIngest).Body[0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_batch_holds_to_its_bytes_even_of_records_at_their_cap()
    {
        await using var collector = await Received.StartAsync();
        await using var sink = new HttpDevSink(collector.Url, "t0ken");
        var big = Fixtures.Send with { CodeBearing = false, Html = new string('x', DevShapes.SendBytes - 2048) };

        for (var i = 0; i < 20; i++)
        {
            sink.Offer(big with { Id = DevShapes.NewId() });
        }

        await Until(() => collector.Posts.Sum(p => p.Body.Count) == 20);
        Assert.All(collector.Posts, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p.Body.ToJsonString()) <= HttpDevSink.BatchBytes));
    }

    [Fact]
    public async Task A_record_past_its_cap_or_that_cannot_be_written_is_dropped_and_the_caller_goes_on()
    {
        await using var collector = await Received.StartAsync();
        await using var sink = new HttpDevSink(collector.Url, "t0ken");

        // Past its cap before it's encoded, and past it only once escaped (each '<' is six bytes as <).
        sink.Offer(Fixtures.Send with { Html = new string('x', DevShapes.SendBytes) });
        sink.Offer(Fixtures.Send with { Html = new string('<', DevShapes.SendBytes / 3) });
        // NaN isn't JSON: its serialization throws, inside Offer.
        sink.Offer(Fixtures.Trace with { DurationMs = double.NaN });
        sink.Offer(Fixtures.Trace);

        await Until(() => collector.Posts.Sum(p => p.Body.Count) == 1);
        await Task.Delay(300, Ct);
        Assert.Equal(1, collector.Posts.Sum(p => p.Body.Count));
    }

    [Fact]
    public async Task With_no_collector_listening_offering_neither_blocks_nor_throws()
    {
        await using var sink = new HttpDevSink(new Uri("http://127.0.0.1:9/"), "t0ken");
        var started = System.Diagnostics.Stopwatch.StartNew();

        for (var i = 0; i < HttpDevSink.Capacity * 3; i++)
        {
            sink.Offer(Fixtures.Trace);
        }

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), started.Elapsed.ToString());
    }

    [Fact]
    public async Task A_collector_that_refuses_a_batch_drops_it_and_the_sink_goes_on()
    {
        await using var collector = await Received.StartAsync(StatusCodes.Status500InternalServerError);
        await using var sink = new HttpDevSink(collector.Url, "t0ken");

        sink.Offer(Fixtures.Trace);
        await Until(() => collector.Posts.Count == 1);
        sink.Offer(Fixtures.Trace);

        await Until(() => collector.Posts.Count == 2);
    }

    internal static class Fixtures
    {
        private static readonly DateTimeOffset At = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        // A job attempt with no W3C trace of its own, linked to the call that enqueued it, that let a lookup through to its vendor.
        public static DevTrace Trace { get; } = new(
            "0192f0c4a1b27c3d8e9f0a1b2c3d4e5f", null, null, "0192f0c4a0007c3d8e9f0a1b2c3d4e5f", "notes.lookup-zip", DevCallKind.Job, "job",
            new DevPrincipal(null, DevPrincipalKind.Platform, "team-1"), At, 12.5,
            [
                new DevStep(DevStepName.Authorize, At, 0.25, null, null),
                new DevStep(DevStepName.Provider, At.AddMilliseconds(10), 8, null, new DevProviderCall("Zips", "lookup", DevDisposition.PassedThrough, 200)),
            ],
            [new DevSql("SELECT n.id FROM notes AS n WHERE n.team = $1", 1.5, 1)],
            [],
            new DevOutcome(DevStatus.Ok, null, null, null, null));

        public static DevSend Send { get; } = new(
            "0192f0c4a1b37c3d8e9f0a1b2c3d4e5f", "0192f0c4a1b27c3d8e9f0a1b2c3d4e5f", DevChannel.Email, "Mail", "send", ["ada@example.com"],
            "Your code", "Your code is 123456.", null, At, CodeBearing: true);
    }
}
