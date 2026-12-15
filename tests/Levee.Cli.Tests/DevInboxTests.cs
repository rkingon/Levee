using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee.Cli.Tests;

/// <summary>
/// The inbox as the CLI reads it, and a webhook's replay as the collector sends it: once, to the one Host it's for, after
/// that Host proves it holds the run's token, with a mark the Host checks.
/// </summary>
public sealed class DevInboxTests : IAsyncLifetime
{
    private const string Token = "run-token";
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
        var host = new FakeHost(Token);

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", "http://127.0.0.1:5100/"))], Token, host,
            TimeProvider.System, Ct);

        Assert.Equal(200, status);
        Assert.Null(message);
        Assert.Equal(("Api", 202, "AcmeHooks", "Standard Webhooks"), (replayed!.Host, replayed.Status, replayed.Webhook, replayed.Signed));
        var post = Assert.Single(host.Posts);
        Assert.Equal("/webhooks/acme/c1", post.Path);
        Assert.Equal("{}", post.Body);
        var mark = DevReplay.Parse(post.Mark)!.Value;
        Assert.False(mark.Fixture);
        Assert.Equal(mark.Mac, DevReplay.Mac(Token, mark.Seconds, mark.Nonce, "127.0.0.1:5100", "/webhooks/acme/c1", "signed", "{}"u8, []));
        Assert.Null(post.Authorization);
    }

    [Fact]
    public async Task A_fixtures_headers_go_as_they_are_each_under_the_mark()
    {
        var host = new FakeHost(Token);

        await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1", new DevInbound.Header("Stripe-Signature", "t=1,v1=ab")), [Launch(("Api", "http://127.0.0.1:5100/"))], Token,
            host, TimeProvider.System, Ct);

        var post = Assert.Single(host.Posts);
        var mark = DevReplay.Parse(post.Mark)!.Value;
        Assert.True(mark.Fixture);
        Assert.Equal("t=1,v1=ab", post.Signature);
        Assert.Equal(mark.Mac, DevReplay.Mac(Token, mark.Seconds, mark.Nonce, "127.0.0.1:5100", "/webhooks/acme/c1", "fixture", "{}"u8,
            [KeyValuePair.Create("Stripe-Signature", "t=1,v1=ab")]));
    }

    [Fact]
    public async Task A_listener_that_cant_prove_the_token_is_sent_nothing()
    {
        var impostor = new FakeHost("another-token");

        var (status, message, replayed) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", "http://127.0.0.1:5100/"))], Token, impostor,
            TimeProvider.System, Ct);

        Assert.Equal(502, status);
        Assert.Null(replayed);
        Assert.Contains("doesn't hold the run's token", message, StringComparison.Ordinal);
        Assert.Empty(impostor.Posts);
        // Nothing of the route or its connection reaches a listener before it proves it's the Host.
        Assert.StartsWith("/?c=", Assert.Single(impostor.Hellos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_Hosts_take_a_host_named_before_anything_is_sent()
    {
        var host = new FakeHost(Token);
        IReadOnlyList<DevLaunch> launches = [Launch(("Api", "http://127.0.0.1:5100/"), ("Partners", "http://127.0.0.1:5101/"))];

        var ambiguous = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), launches, Token, host, TimeProvider.System, Ct);
        var named = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1") with { Host = "partners" }, launches, Token, host, TimeProvider.System, Ct);

        Assert.Equal(409, ambiguous.Status);
        Assert.Contains("Fix: --host Api", ambiguous.Message, StringComparison.Ordinal);
        Assert.Equal("Partners", named.Replayed!.Host);
        Assert.Equal(5101, Assert.Single(host.Posts).Port);
    }

    [Theory]
    [InlineData("webhooks/acme/c1")]
    [InlineData("//evil.example/x")]
    [InlineData("http://127.0.0.1:5100/x")]
    [InlineData("/webhooks/../ops/charge")]
    [InlineData("/webhooks\\acme")]
    public async Task A_route_thats_not_a_path_on_the_Host_is_refused(string route)
    {
        var host = new FakeHost(Token);

        var (status, _, _) = await DevInbound.ReplayAsync(Replay(route), [Launch(("Api", "http://127.0.0.1:5100/"))], Token, host, TimeProvider.System, Ct);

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
        var host = new FakeHost(Token);

        var (status, _, _) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1", new DevInbound.Header(name, "x")), [Launch(("Api", "http://127.0.0.1:5100/"))], Token, host,
            TimeProvider.System, Ct);

        Assert.Equal(400, status);
        Assert.Empty(host.Posts);
    }

    [Fact]
    public async Task A_Host_listed_off_this_machine_is_sent_nothing()
    {
        var host = new FakeHost(Token);

        var (status, _, _) = await DevInbound.ReplayAsync(Replay("/webhooks/acme/c1"), [Launch(("Api", "http://10.0.0.5:5100/"))], Token, host, TimeProvider.System, Ct);

        Assert.Equal(400, status);
        Assert.Empty(host.Hellos);
    }

    private static DevInbound.Replay Replay(string route, params DevInbound.Header[] headers) =>
        new(null, route, Convert.ToBase64String("{}"u8), headers.Length > 0 ? headers : null);

    private static DevLaunch Launch(params (string Name, string Url)[] hosts) =>
        new(DevShapes.NewId(), DevProcess.Current, [.. hosts.Select(h => new DevRunnable(h.Name, $"src/{h.Name}/{h.Name}.csproj", false, true, false, true, h.Url))]);

    /// <summary>A Host's dev side as the collector meets it: a hello answered with its token, a replay taken by a webhook route.</summary>
    private sealed class FakeHost(string token) : HttpMessageHandler
    {
        public List<string> Hellos { get; } = [];

        public List<(int Port, string Path, string Body, string? Mark, string? Signature, string? Authorization)> Posts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (request.Method.Method == DevReplay.HelloMethod)
            {
                var challenge = uri.Query.TrimStart('?')[2..];
                Hellos.Add(uri.PathAndQuery);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { proof = DevReplay.Hello(token, challenge, uri.Authority) }), Encoding.UTF8, "application/json"),
                };
            }
            Posts.Add((uri.Port, uri.PathAndQuery, await request.Content!.ReadAsStringAsync(cancellationToken), One(request, DevReplay.Header), One(request, "Stripe-Signature"),
                request.Headers.Authorization?.ToString()));
            var answer = new HttpResponseMessage(HttpStatusCode.Accepted);
            answer.Headers.Add(DevReplay.WebhookAnswer, "AcmeHooks");
            answer.Headers.Add(DevReplay.SignedAnswer, One(request, DevReplay.FixtureHeaders) is null ? "Standard Webhooks" : "fixture");
            return answer;
        }

        private static string? One(HttpRequestMessage request, string name) => request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
    }
}
