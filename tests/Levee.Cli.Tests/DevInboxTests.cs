using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Cli.Tests;

/// <summary>
/// The inbox as the CLI reads it, and a webhook's replay as the collector sends it: once, to the one Host it's for, after
/// that Host proves it holds the run's token, with a mark the Host checks.
/// </summary>
public sealed class DevInboxTests : IAsyncLifetime
{
    private const string Token = "run-token";

    private const string Launched = "one";

    /// <summary>The credential dev hands the Host of that name, of <see cref="Launch"/>'s launch.</summary>
    private static string Credential(string host) => DevCollector.HostCredential(Token, Launched, $"src/{host}/{host}.csproj");
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly string _root = Directory.CreateTempSubdirectory("levee-inbox-").FullName;
    private DevCollector _collector = null!;
    private HttpClient _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct, sends: 10);
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = _collector.Url };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static DevSend Send(string id, string to, DevChannel channel = DevChannel.Email, bool code = false) =>
        new(id, "c0ffee00c0ffee00c0ffee00c0ffee00", channel, "acme_mail", "messages.send", [to], "Your code", "It's 123456.", null, Now, code);

    private async Task IngestAsync(params DevSend[] sends) =>
        Assert.Equal(HttpStatusCode.Accepted, (await _http.PostAsync(DevShapes.SendsIngest.TrimStart('/'),
            new StringContent(JsonSerializer.Serialize(sends, DevJson.Wire), Encoding.UTF8, "application/json"), Ct)).StatusCode);

    private async Task<JsonArray> SendsAsync(string query) => JsonNode.Parse(await _http.GetStringAsync($"sends{query}", Ct))!.AsArray();

    [Fact]
    public async Task The_inbox_keeps_to_a_recipient_or_a_channel()
    {
        await IngestAsync(Send("a1", "ada@example.com"), Send("b1", "bo@example.com"), Send("t1", "+15550100", DevChannel.Sms));

        Assert.Equal(new[] { "a1" }, (await SendsAsync("?to=ADA@example.com")).Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal(new[] { "t1" }, (await SendsAsync("?channel=sms")).Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal(3, (await SendsAsync("")).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("sends?channel=fax", Ct)).StatusCode);
    }

    [Fact]
    public async Task One_delivery_sent_twice_is_kept_once()
    {
        await IngestAsync(Send("k1", "ada@example.com"));
        await IngestAsync(Send("k1", "ada@example.com"));

        Assert.Single(await SendsAsync(""));
    }

    [Fact]
    public async Task A_code_is_listed_without_its_bodies_and_read_whole_only_by_its_recipient()
    {
        await IngestAsync(Send("c1", "ada@example.com", code: true));

        var listed = Assert.Single(await SendsAsync(""))!;
        var codes = JsonNode.Parse(await _http.GetStringAsync("codes?to=ada@example.com", Ct))!.AsArray();

        Assert.Null(listed["text"]);
        Assert.Equal("It's 123456.", Assert.Single(codes)!["text"]!.GetValue<string>());
        Assert.Contains("(a code: dotnet levee dev inbox --code --to ada@example.com)", DevVerbs.Line(Send("c1", "ada@example.com", code: true).Listed()), StringComparison.Ordinal);
        Assert.Contains("It's 123456.", DevVerbs.Code(Send("c1", "ada@example.com", code: true)), StringComparison.Ordinal);
    }

    /// <summary>A collector of the checkout's that answers a replay after <paramref name="after"/>, or never.</summary>
    private static async Task<WebApplication> SlowCollectorAsync(TimeSpan after, string? inbox = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.MapPost("/inbound/replay", async (HttpContext http) =>
        {
            await Task.Delay(after, http.RequestAborted);
            return Results.Json(new DevInbound.Replayed("Api", "/webhooks/acme/c1", 202, "AcmeHooks", "Standard Webhooks", null) { Inbox = inbox }, DevJson.Served);
        });
        await app.StartAsync();
        return app;
    }

    private static string UrlOf(WebApplication app) => app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    [Fact]
    public async Task A_replay_waits_out_the_collectors_own_wait_on_the_Host()
    {
        // The Host took 12 seconds: within the collector's own 30, so its answer is the one the CLI says.
        await using var collector = await SlowCollectorAsync(TimeSpan.FromSeconds(12));
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile(UrlOf(collector), "http://x.collector.localhost:1", "t0ken", DevProcess.Current));
        var payload = Path.Combine(_root, "payload.json");
        File.WriteAllText(payload, "{}");
        using var output = new StringWriter();

        var code = await DevVerbs.InboundAsync(Args.Parse(["inbound", "/webhooks/acme/c1", "--file", payload]), _root, output, Ct);

        Assert.Equal(0, code);
        Assert.Contains("answered 202", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_replay_its_sources_filter_declined_says_nothing_was_kept()
    {
        await using var collector = await SlowCollectorAsync(TimeSpan.Zero, inbox: "declined");
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile(UrlOf(collector), "http://x.collector.localhost:1", "t0ken", DevProcess.Current));
        var payload = Path.Combine(_root, "payload.json");
        File.WriteAllText(payload, "{}");
        using var output = new StringWriter();

        var code = await DevVerbs.InboundAsync(Args.Parse(["inbound", "/webhooks/acme/c1", "--file", payload]), _root, output, Ct);

        Assert.Equal(0, code);
        Assert.Contains("answered 202, declined by its source's filter: nothing kept.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_whose_answer_never_comes_says_what_may_have_happened_and_one_never_sent_says_no_collector_runs()
    {
        await using var collector = await SlowCollectorAsync(Timeout.InfiniteTimeSpan);
        var file = new DevCollectorFile(UrlOf(collector), "http://x.collector.localhost:1", "t0ken", DevProcess.Current);
        using var taken = new DevClient(DevClient.Http(file, TimeSpan.FromSeconds(1)));
        using var unreached = new DevClient(DevClient.Http(file with { Url = "http://127.0.0.1:9/" }, TimeSpan.FromSeconds(1)));

        var lost = await Assert.ThrowsAsync<CliException>(() => taken.PostAsync("/inbound/replay", new { }, Ct, lost: "It may have been taken."));
        var never = await Assert.ThrowsAsync<CliException>(() => unreached.PostAsync("/inbound/replay", new { }, Ct, lost: "It may have been taken."));

        Assert.Equal("It may have been taken.", lost.Message);
        Assert.Equal(DevClient.NotRunning, never.Message);
    }

    [Fact]
    public async Task A_code_asked_for_names_whose()
    {
        var refused = await Assert.ThrowsAsync<CliException>(() => DevVerbs.InboxAsync(Args.Parse(["inbox", "--code"]), _root, TextWriter.Null, Ct));

        Assert.Contains("Fix: dotnet levee dev inbox --code --to <your-address>", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_html_body_is_listed_as_its_text()
    {
        var line = DevVerbs.Line(Send("h1", "ada@example.com") with { Subject = null, Text = null, Html = "<p>Hello <b>Ada</b> &amp; co</p>" });

        Assert.Contains("Hello Ada & co", line, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_replay_goes_once_to_the_Host_that_proves_it_holds_the_token_with_a_mark_it_can_check()
    {
        await using var host = await FakeHost.StartAsync(Credential("Api"));

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", host.Url))], Token, TimeProvider.System, Ct);

        Assert.Equal(200, status);
        Assert.Null(message);
        Assert.Equal(("Api", 202, "AcmeHooks", "Standard Webhooks"), (replayed!.Host, replayed.Status, replayed.Webhook, replayed.Signed));
        var post = Assert.Single(host.Posts);
        Assert.Equal("/webhooks/acme/c1", post.Path);
        Assert.Equal("{}", post.Body);
        var mark = DevReplay.Parse(post.Mark)!.Value;
        Assert.False(mark.Fixture);
        Assert.Equal(mark.Mac, DevReplay.Mac(Credential("Api"), mark.Seconds, mark.Nonce, host.Authority, "/webhooks/acme/c1", "signed", "{}"u8, []));
        Assert.Null(post.Authorization);
        Assert.Equal(Assert.Single(host.Hellos).Connection, post.Connection);
    }

    [Fact]
    public async Task A_replay_rides_the_connection_the_hello_proved_and_none_other()
    {
        await using var host = await FakeHost.StartAsync(Credential("Api"), closesAfterHello: true);

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", host.Url))], Token, TimeProvider.System, Ct);

        Assert.Equal(502, status);
        Assert.Null(replayed);
        Assert.Contains("nothing was sent", message, StringComparison.Ordinal);
        Assert.Single(host.Hellos);
        Assert.Empty(host.Posts);
    }

    [Fact]
    public async Task A_hello_or_an_answer_is_read_to_its_cap_and_no_further()
    {
        await using var padded = await FakeHost.StartAsync(Credential("Api"), helloPadding: DevHostConnection.MaxHello);
        await using var endless = await FakeHost.StartAsync(Credential("Api"), refusal: Refusal.Endless);

        var (status, message, _) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", padded.Url))], Token, TimeProvider.System, Ct);
        // A refusal whose body never ends is answered by its status, not waited out.
        var (_, _, refused) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", endless.Url))], Token, TimeProvider.System, Ct)
            .WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(502, status);
        Assert.Contains("doesn't hold the credential this run handed it", message, StringComparison.Ordinal);
        Assert.Empty(padded.Posts);
        Assert.Equal((400, null, null), (refused!.Status, refused.Webhook, refused.Message));
    }

    [Fact]
    public async Task A_refusal_whose_message_stalls_is_answered_by_the_status_it_sent()
    {
        await using var stalled = await FakeHost.StartAsync(Credential("Api"), refusal: Refusal.Stalls);

        // Its message waited for a few seconds, never the replay's whole deadline, and the 400 kept.
        var (status, message, refused) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", stalled.Url))], Token, TimeProvider.System, Ct)
            .WaitAsync(TimeSpan.FromSeconds(15), Ct);

        Assert.Equal((200, null), (status, message));
        Assert.Equal((400, null, null), (refused!.Status, refused.Webhook, refused.Message));
    }

    [Fact]
    public async Task A_fixtures_headers_go_as_they_are_each_under_the_mark()
    {
        await using var host = await FakeHost.StartAsync(Credential("Api"));

        await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1", new DevInbound.Header("Stripe-Signature", "t=1,v1=ab")), [Launch(("Api", host.Url))], Token,
            TimeProvider.System, Ct);

        var post = Assert.Single(host.Posts);
        var mark = DevReplay.Parse(post.Mark)!.Value;
        Assert.True(mark.Fixture);
        Assert.Equal("t=1,v1=ab", post.Signature);
        Assert.Equal(mark.Mac, DevReplay.Mac(Credential("Api"), mark.Seconds, mark.Nonce, host.Authority, "/webhooks/acme/c1", "fixture", "{}"u8,
            [KeyValuePair.Create("Stripe-Signature", "t=1,v1=ab")]));
    }

    [Fact]
    public async Task A_listener_that_cant_prove_the_token_is_sent_nothing()
    {
        await using var impostor = await FakeHost.StartAsync("another-token");

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", impostor.Url))], Token, TimeProvider.System, Ct);

        Assert.Equal(502, status);
        Assert.Null(replayed);
        Assert.Contains("doesn't hold the credential this run handed it", message, StringComparison.Ordinal);
        Assert.Empty(impostor.Posts);
        // Nothing of the route or its connection reaches a listener before it proves it's the Host.
        Assert.StartsWith("/?c=", Assert.Single(impostor.Hellos).Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_Hosts_take_a_host_named_before_anything_is_sent()
    {
        await using var api = await FakeHost.StartAsync(Credential("Api"));
        await using var partners = await FakeHost.StartAsync(Credential("Partners"));
        IReadOnlyList<DevLaunch> launches = [Launch(("Api", api.Url), ("Partners", partners.Url))];

        var ambiguous = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), launches, Token, TimeProvider.System, Ct);
        var named = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1") with { Host = "partners" }, launches, Token, TimeProvider.System, Ct);

        Assert.Equal(409, ambiguous.Status);
        Assert.Contains("Fix: --host Api", ambiguous.Message, StringComparison.Ordinal);
        Assert.Equal("Partners", named.Replayed!.Host);
        Assert.Single(partners.Posts);
        Assert.Empty(api.Hellos);
    }

    [Theory]
    [InlineData("another Host's credential")]
    [InlineData("the run's token")]
    public async Task A_Host_holding_another_Hosts_credential_or_the_runs_token_is_sent_nothing(string holds)
    {
        // What answers at Partners' URL holds Api's credential (a Host of the run on a port Partners held), or the run's own.
        await using var impostor = await FakeHost.StartAsync(holds == "the run's token" ? Token : Credential("Api"));
        IReadOnlyList<DevLaunch> launches = [Launch(("Partners", impostor.Url))];

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1") with { Host = "Partners" }, launches, Token, TimeProvider.System, Ct);

        Assert.Equal(502, status);
        Assert.Null(replayed);
        Assert.Contains("isn't Partners as this run started it", message, StringComparison.Ordinal);
        Assert.Empty(impostor.Posts);
    }

    [Fact]
    public async Task A_Host_two_launches_list_is_sent_nothing_at_one_url_or_two()
    {
        await using var api = await FakeHost.StartAsync(Credential("Api"));
        IReadOnlyList<DevLaunch> launches =
        [
            Launch(("Api", api.Url)),
            new("joined", DevProcess.Current, [new DevRunnable("Api", "src/Api/Api.csproj", false, true, false, true, api.Url)]),
        ];

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), launches, Token, TimeProvider.System, Ct);

        Assert.Equal(409, status);
        Assert.Null(replayed);
        Assert.Contains("Fix: stop the second dotnet levee dev", message, StringComparison.Ordinal);
        Assert.Empty(api.Hellos);
    }

    [Fact]
    public async Task A_Host_of_a_joined_launch_proves_with_the_credential_its_launch_handed_it()
    {
        await using var api = await FakeHost.StartAsync(Credential("Api"));
        await using var joined = await FakeHost.StartAsync(DevCollector.HostCredential(Token, "joined", "src/Partners/Partners.csproj"));
        IReadOnlyList<DevLaunch> launches =
        [
            Launch(("Api", api.Url)),
            new("joined", DevProcess.Current, [new DevRunnable("Partners", "src/Partners/Partners.csproj", false, true, false, true, joined.Url)]),
        ];

        var replayed = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1") with { Host = "Partners" }, launches, Token, TimeProvider.System, Ct);

        Assert.Equal(("Partners", 202), (replayed.Replayed!.Host, replayed.Replayed.Status));
        Assert.Single(joined.Posts);
        Assert.Empty(api.Hellos);
    }

    [Theory]
    [InlineData("webhooks/acme/c1")]
    [InlineData("//evil.example/x")]
    [InlineData("http://127.0.0.1:5100/x")]
    [InlineData("/webhooks/../ops/charge")]
    [InlineData("/webhooks\\acme")]
    public async Task A_route_thats_not_a_path_on_the_Host_is_refused(string route)
    {
        await using var host = await FakeHost.StartAsync(Credential("Api"));

        var (status, _, _) = await DevInbound.ReplayAsync(Replay(route), [Launch(("Api", host.Url))], Token, TimeProvider.System, Ct);

        Assert.Equal(400, status);
        Assert.Empty(host.Hellos);
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("Authorization")]
    [InlineData("Levee-Dev-Replay")]
    [InlineData("Bad Header")]
    public async Task A_fixture_header_that_frames_or_marks_the_request_is_refused(string name)
    {
        await using var host = await FakeHost.StartAsync(Credential("Api"));

        var (status, _, _) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1", new DevInbound.Header(name, "x")), [Launch(("Api", host.Url))], Token,
            TimeProvider.System, Ct);

        Assert.Equal(400, status);
        Assert.Empty(host.Posts);
    }

    [Fact]
    public async Task A_Host_listed_off_this_machine_is_sent_nothing()
    {
        var (status, _, _) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", "http://10.0.0.5:5100/"))], Token, TimeProvider.System, Ct);

        Assert.Equal(400, status);
    }

    private static DevInbound.Replay Replay(string route, params DevInbound.Header[] headers) =>
        new(null, route, Convert.ToBase64String("{}"u8), headers.Length > 0 ? headers : null);

    private static DevLaunch Launch(params (string Name, string Url)[] hosts) =>
        new(Launched, DevProcess.Current, [.. hosts.Select(h => new DevRunnable(h.Name, $"src/{h.Name}/{h.Name}.csproj", false, true, false, true, h.Url))]);

    internal sealed record Hello(string Path, string Connection);

    internal sealed record Post(string Path, string Connection, string Body, string? Mark, string? Signature, string? Authorization);

    public enum Refusal
    {
        None,
        Endless,
        Stalls,
    }

    /// <summary>A Host's dev side on a real loopback port: a hello answered with its token, a replay taken by a webhook route.</summary>
    private sealed class FakeHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeHost(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public string Authority => new Uri(Url).Authority;

        public ConcurrentQueue<Hello> Hellos { get; } = new();

        public ConcurrentQueue<Post> Posts { get; } = new();

        /// <param name="helloPadding">Characters of padding the hello's answer carries beside its proof.</param>
        /// <param name="refusal">How a replay is refused, where it is: a body that never ends, or one that stops short and stalls.</param>
        public static async Task<FakeHost> StartAsync(string token, bool closesAfterHello = false, int helloPadding = 0, Refusal refusal = Refusal.None)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            FakeHost? self = null;
            app.Run(async http =>
            {
                var request = http.Request;
                if (request.Method == DevReplay.HelloMethod)
                {
                    self!.Hellos.Enqueue(new Hello(request.Path + request.QueryString, http.Connection.Id));
                    if (closesAfterHello)
                    {
                        http.Response.Headers.Connection = "close";
                    }
                    await http.Response.WriteAsJsonAsync(new { proof = DevReplay.Hello(token, request.Query["c"].ToString(), request.Host.Value!), pad = new string(' ', helloPadding) });
                    return;
                }
                using var reader = new StreamReader(request.Body);
                self!.Posts.Enqueue(new Post(request.Path + request.QueryString, http.Connection.Id, await reader.ReadToEndAsync(http.RequestAborted),
                    One(request, DevReplay.Header), One(request, "Stripe-Signature"), One(request, "Authorization")));
                if (refusal != Refusal.None)
                {
                    http.Response.StatusCode = StatusCodes.Status400BadRequest;
                    var chunk = new byte[16 * 1024];
                    try
                    {
                        if (refusal == Refusal.Stalls)
                        {
                            await http.Response.Body.WriteAsync("{\"mess"u8.ToArray(), http.RequestAborted);
                            await http.Response.Body.FlushAsync(http.RequestAborted);
                            await Task.Delay(Timeout.Infinite, http.RequestAborted);
                        }
                        while (!http.RequestAborted.IsCancellationRequested)
                        {
                            await http.Response.Body.WriteAsync(chunk, http.RequestAborted);
                        }
                    }
                    catch (Exception e) when (e is OperationCanceledException or IOException)
                    {
                    }
                    return;
                }
                http.Response.StatusCode = StatusCodes.Status202Accepted;
                http.Response.Headers[DevReplay.WebhookAnswer] = "AcmeHooks";
                http.Response.Headers[DevReplay.SignedAnswer] = One(request, DevReplay.FixtureHeaders) is null ? "Standard Webhooks" : "fixture";
            });
            await app.StartAsync();
            var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            self = new FakeHost(app, url);
            return self;
        }

        private static string? One(HttpRequest request, string name) => request.Headers.TryGetValue(name, out var values) ? values.ToString() : null;

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
