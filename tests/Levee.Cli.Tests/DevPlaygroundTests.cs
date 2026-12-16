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
/// The UI's playground: one operation run on a Host dev runs, through its own <c>/ops</c>, as the caller the claims or a pasted
/// token make; sent only to a Host that proved on that same connection it's the run's, and never twice.
/// </summary>
public sealed class DevPlaygroundTests : IAsyncLifetime
{
    private const string RunToken = "run-token";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<FakeHost> _hosts = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }
    }

    /// <summary>The credential dev hands the Host of that name, in <see cref="Run"/>'s launch.</summary>
    private static string Credential(string name = "Api", string launch = "one") => DevCollector.HostCredential(RunToken, launch, $"/app/{name}/{name}.csproj");

    private async Task<FakeHost> HostAsync(Hello hello = Hello.Proves, Func<HttpContext, Task>? ops = null, string path = "/ops", Found found = Found.Says,
        string? holds = null)
    {
        var host = await FakeHost.StartAsync(holds ?? Credential(), hello, ops, path, found);
        _hosts.Add(host);
        return host;
    }

    private static DevLaunch[] Run(params DevRunnable[] runnables) => [new DevLaunch("one", DevProcess.Current, runnables)];

    private static DevRunnable Api(string url, bool signsIn = false, bool development = true, string name = "Api") =>
        new(name, $"/app/{name}/{name}.csproj", Web: false, Listens: true, SignsIn: signsIn, Development: development, Url: url);

    private static DevPlayground.Ask Ask(string? operation = "notes.create", string? input = """{"title":"hi"}""", string? token = null, string? host = null,
        params (string Name, string Value)[] claims) =>
        new(host, operation, input is null ? null : JsonDocument.Parse(input).RootElement,
            token is null && claims.Length == 0 ? [new("sub", "ada"), new("tenant", "acme")] : [.. claims.Select(c => new DevPlayground.Claim(c.Name, c.Value))], token);

    private static Task<(int Status, string? Message, DevPlayground.Answer? Answer)> SendAsync(DevPlayground.Ask ask, IReadOnlyList<DevLaunch> launches) =>
        DevPlayground.SendAsync(ask, launches, RunToken, Ct);

    [Fact]
    public async Task An_operation_runs_once_on_the_proven_connection_as_the_claims_in_their_order()
    {
        var host = await HostAsync();

        var (status, message, answer) = await SendAsync(Ask(claims: [("sub", "ada"), ("tenant", "acme")]), Run(Api(host.Url)));

        Assert.True(status == 200, message);
        Assert.Equal(201, answer!.Status);
        Assert.Contains("\"created\":true", answer.Body, StringComparison.Ordinal);
        var hello = Assert.Single(host.Requests, r => r.Method == DevReplay.HelloMethod);
        var post = Assert.Single(host.Requests, r => r.Method == "POST");
        Assert.Equal("/ops", hello.Path);
        Assert.Equal("/ops/notes.create", post.Path);
        Assert.All(host.Requests, r => Assert.Equal(hello.Connection, r.Connection));
        Assert.Equal([DevReplay.PathsMethod, DevReplay.HelloMethod, "POST"], host.Requests.Select(r => r.Method));
        Assert.Equal("""{"title":"hi"}""", post.Body);
        var values = DevelopmentToken.Read(post.Authorization!["Bearer ".Length..])!;
        Assert.Equal([KeyValuePair.Create("sub", "ada"), KeyValuePair.Create("tenant", "acme")], values);
        // Nothing of the browser's or the collector's goes on: its cookie, its antiforgery header, the run's token.
        Assert.All(host.Requests, r => Assert.Null(r.Cookie));
        Assert.All(host.Requests, r => Assert.Null(r.Antiforgery));
        Assert.DoesNotContain(host.Requests, r => r.Authorization?.Contains(RunToken, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Without_an_operation_it_lists_the_catalog_as_that_caller()
    {
        var host = await HostAsync();

        var (status, _, answer) = await SendAsync(Ask(operation: null, input: null), Run(Api(host.Url)));

        Assert.Equal(200, status);
        Assert.Equal(200, answer!.Status);
        Assert.Contains(host.Requests, r => r.Method == "GET" && r.Path == "/ops");
        Assert.DoesNotContain(host.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task A_pasted_token_goes_as_it_is_past_a_development_tokens_length()
    {
        var host = await HostAsync();
        var pasted = "eyJ" + new string('a', 5000);

        var (status, message, _) = await SendAsync(Ask(token: "Bearer " + pasted), Run(Api(host.Url, signsIn: true)));

        Assert.True(status == 200, message);
        Assert.Equal($"Bearer {pasted}", host.Requests.Single(r => r.Method == "POST").Authorization);
    }

    [Theory]
    [InlineData("claims and a token")]
    [InlineData("a claim named twice")]
    [InlineData("a blank claim")]
    [InlineData("claims past a token's length")]
    [InlineData("a token with a space")]
    [InlineData("an Identity Host and claims")]
    [InlineData("a name that isn't an operation's")]
    public async Task A_call_it_can_t_make_rightly_is_refused_before_anything_is_sent(string which)
    {
        var host = await HostAsync();
        var ask = which switch
        {
            "claims and a token" => Ask(token: "abc", claims: [("sub", "ada")]),
            "a claim named twice" => Ask(claims: [("sub", "ada"), ("sub", "bob")]),
            "a blank claim" => Ask(claims: [("sub", " ")]),
            "claims past a token's length" => Ask(claims: [.. Enumerable.Range(0, 16).Select(i => ($"c{i}", new string('v', 256)))]),
            "a token with a space" => Ask(token: "abc def"),
            "a name that isn't an operation's" => Ask(operation: "../admin"),
            _ => Ask(),
        };

        var (status, message, answer) = await SendAsync(ask, Run(Api(host.Url, signsIn: which == "an Identity Host and claims")));

        Assert.Equal(400, status);
        Assert.Null(answer);
        Assert.Contains("Fix:", message, StringComparison.Ordinal);
        Assert.Empty(host.Requests);
    }

    [Fact]
    public async Task Operations_the_Host_moved_without_saying_where_are_called_where_the_call_names_them()
    {
        var host = await HostAsync(path: "/api/ops", found: Found.Silent);

        var unnamed = await SendAsync(Ask(), Run(Api(host.Url)));
        var (status, message, answer) = await SendAsync(Ask() with { Path = "/api/ops" }, Run(Api(host.Url)));

        Assert.Equal(502, unnamed.Status);
        Assert.Contains("o.Paths.Operations", unnamed.Message, StringComparison.Ordinal);
        Assert.True(status == 200, message);
        Assert.Equal(201, answer!.Status);
        Assert.Equal([$"{DevReplay.PathsMethod} /", $"{DevReplay.HelloMethod} /ops", $"{DevReplay.HelloMethod} /api/ops", "POST /api/ops/notes.create"],
            host.Requests.Select(r => $"{r.Method} {r.Path}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Operations_the_Host_moved_are_called_where_it_says_it_maps_them_unless_the_call_names_them(string? path)
    {
        var host = await HostAsync(path: "/api/ops");

        var (status, message, answer) = await SendAsync(Ask() with { Path = path }, Run(Api(host.Url)));

        Assert.True(status == 200, message);
        Assert.Equal(("/api/ops", 201), (answer!.Path, answer.Status));
        Assert.Equal([$"{DevReplay.PathsMethod} /", $"{DevReplay.HelloMethod} /api/ops", "POST /api/ops/notes.create"], host.Requests.Select(r => $"{r.Method} {r.Path}"));
    }

    [Theory]
    [InlineData(Found.Silent)]
    [InlineData(Found.Refuses)]
    [InlineData(Found.NotAnObject)]
    public async Task A_Host_that_doesn_t_say_where_is_called_at_ops(Found found)
    {
        var host = await HostAsync(found: found);

        var (status, message, answer) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.True(status == 200, message);
        Assert.Equal(("/ops", 201), (answer!.Path, answer.Status));
    }

    [Fact]
    public async Task Where_a_Host_says_is_taken_only_proved_with_the_runs_token_and_only_one_place()
    {
        var lying = await HostAsync(path: "/api/ops", found: Found.Lies);
        var several = await HostAsync(found: Found.Several);
        var unproved = await HostAsync(Hello.Wrong);

        var (lied, liedMessage, _) = await SendAsync(Ask(), Run(Api(lying.Url)));
        var (both, bothMessage, _) = await SendAsync(Ask(), Run(Api(several.Url)));
        var (wrong, wrongMessage, _) = await SendAsync(Ask(), Run(Api(unproved.Url)));

        Assert.Equal((502, true), (lied, liedMessage!.Contains("nothing was sent", StringComparison.Ordinal)));
        Assert.Equal((409, true), (both, bothMessage!.Contains("/ops, /v2/ops", StringComparison.Ordinal)));
        Assert.Equal((502, true), (wrong, wrongMessage!.Contains("nothing was sent", StringComparison.Ordinal)));
        // What it said unproved isn't taken: its operations are asked for at /ops, where it has none.
        Assert.Equal([$"{DevReplay.PathsMethod} /", $"{DevReplay.HelloMethod} /ops"], lying.Requests.Select(r => $"{r.Method} {r.Path}"));
        Assert.Equal([DevReplay.PathsMethod], several.Requests.Select(r => r.Method));
        Assert.DoesNotContain(unproved.Requests, r => r.Method == "POST");
        Assert.All(lying.Requests.Concat(several.Requests).Concat(unproved.Requests), r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task A_connection_closed_after_saying_where_is_never_replaced()
    {
        var host = await HostAsync(found: Found.Closes);

        var (status, message, _) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Contains("nothing was sent", message, StringComparison.Ordinal);
        Assert.Equal([DevReplay.PathsMethod], host.Requests.Select(r => r.Method));
    }

    [Theory]
    [InlineData(null, "notes.create")]
    [InlineData("", "notes.create")]
    [InlineData("  ", null)]
    [InlineData("Bearer ", null)]
    public async Task Without_claims_or_a_token_it_calls_as_anyone_with_no_credential_even_a_Host_that_signs_people_in(string? token, string? operation)
    {
        var host = await HostAsync();

        var (status, message, answer) = await SendAsync(new DevPlayground.Ask(null, operation, null, [], token), Run(Api(host.Url, signsIn: true)));

        Assert.True(status == 200, message);
        Assert.Equal(operation is null ? 200 : 201, answer!.Status);
        Assert.Contains(host.Requests, r => r.Method == (operation is null ? "GET" : "POST"));
        Assert.All(host.Requests, r => Assert.Null(r.Authorization));
    }

    [Theory]
    [InlineData("ops")]
    [InlineData("//evil.example/ops")]
    [InlineData("/ops/../admin")]
    [InlineData("/ops?x=1")]
    [InlineData("/ops/")]
    public async Task A_path_that_isnt_one_is_refused_before_anything_is_sent(string path)
    {
        var host = await HostAsync();

        var (status, message, _) = await SendAsync(Ask() with { Path = path }, Run(Api(host.Url)));

        Assert.Equal(400, status);
        Assert.Contains("Fix:", message, StringComparison.Ordinal);
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData(Hello.Missing)]
    [InlineData(Hello.Wrong)]
    public async Task A_Host_that_doesn_t_prove_it_s_the_runs_with_Levees_operations_is_sent_no_credential(Hello hello)
    {
        var host = await HostAsync(hello);

        var (status, message, _) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Contains("nothing was sent", message, StringComparison.Ordinal);
        Assert.Equal([DevReplay.PathsMethod, DevReplay.HelloMethod], host.Requests.Select(r => r.Method));
        Assert.All(host.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task A_Host_that_never_answers_its_hello_is_sent_nothing_and_said_so()
    {
        var host = await HostAsync(Hello.Stalls);

        var (status, message, _) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Contains($"didn't answer at {host.Url}", message, StringComparison.Ordinal);
        Assert.Contains("nothing was sent", message, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task A_connection_closed_after_its_proof_is_never_replaced()
    {
        var host = await HostAsync(Hello.ProvesThenCloses);

        var (status, message, _) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Contains("nothing was sent", message, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task A_call_whose_answer_never_came_says_it_may_have_run_and_isn_t_sent_again()
    {
        var host = await HostAsync(ops: http =>
        {
            http.Abort();
            return Task.CompletedTask;
        });

        var (status, message, _) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Contains("notes.create may have run on Api", message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev trace --operation notes.create", message, StringComparison.Ordinal);
        Assert.Single(host.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task An_answer_is_read_to_its_cap_whatever_length_it_claims_and_a_redirect_is_answered_not_followed()
    {
        var big = await HostAsync(ops: async http =>
        {
            http.Response.ContentType = "application/json";
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < 40; i++)
            {
                await http.Response.Body.WriteAsync(chunk);
            }
        });
        var moved = await HostAsync(ops: http =>
        {
            http.Response.Redirect("http://127.0.0.1:1/elsewhere");
            return Task.CompletedTask;
        });

        var (_, _, cut) = await SendAsync(Ask(), Run(Api(big.Url)));
        var (_, _, redirected) = await SendAsync(Ask(), Run(Api(moved.Url)));

        Assert.True(cut!.Truncated);
        Assert.Equal(DevPlayground.MaxAnswer, Encoding.UTF8.GetByteCount(cut.Body));
        Assert.Equal(302, redirected!.Status);
        Assert.Single(moved.Requests, r => r.Method == "POST");
    }

    [Theory]
    [InlineData("another Host's credential")]
    [InlineData("the run's token")]
    [InlineData("its credential of another launch")]
    public async Task A_Host_holding_another_Hosts_credential_or_the_runs_token_is_sent_no_credential(string holds)
    {
        var host = await HostAsync(holds: holds switch
        {
            "the run's token" => RunToken,
            "another Host's credential" => Credential("Worker"),
            _ => Credential(launch: "two"),
        });

        var (status, message, answer) = await SendAsync(Ask(), Run(Api(host.Url)));

        Assert.Equal(502, status);
        Assert.Null(answer);
        Assert.Contains("isn't Api as this run started it", message, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Requests, r => r.Method == "POST");
        Assert.All(host.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task Two_Hosts_of_one_collector_each_prove_with_their_own()
    {
        var api = await HostAsync();
        var worker = await HostAsync(holds: Credential("Worker"));
        var launches = Run(Api(api.Url), Api(worker.Url, name: "Worker"));

        Assert.Equal(200, (await SendAsync(Ask(host: "Api"), launches)).Status);
        Assert.Equal(200, (await SendAsync(Ask(host: "Worker"), launches)).Status);
        Assert.Single(api.Requests, r => r.Method == "POST");
        Assert.Single(worker.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task It_goes_only_to_one_Host_dev_runs_in_Development_that_listens_at_one_url()
    {
        var host = await HostAsync();
        var site = new DevRunnable("Site", "/app/Site/Site.csproj", Web: true, Listens: true, SignsIn: false, Development: true, Url: host.Url);

        Assert.Equal(404, (await SendAsync(Ask(), Run(site))).Status);
        Assert.Equal(404, (await SendAsync(Ask(), Run(Api(host.Url, development: false)))).Status);
        Assert.Equal(404, (await SendAsync(Ask(host: "Nope"), Run(Api(host.Url)))).Status);
        Assert.Equal(409, (await SendAsync(Ask(), Run(Api(host.Url), Api("http://127.0.0.1:2", name: "Worker")))).Status);
        Assert.Equal(409, (await SendAsync(Ask(host: "Api"), [.. Run(Api(host.Url)), new DevLaunch("two", DevProcess.Current, [Api("http://127.0.0.1:2")])])).Status);
        // At one URL too: each launch hands its Api a credential of its own, and the call proves one.
        Assert.Equal(409, (await SendAsync(Ask(host: "Api"), [.. Run(Api(host.Url)), new DevLaunch("two", DevProcess.Current, [Api(host.Url)])])).Status);
        Assert.Equal(400, (await SendAsync(Ask(), Run(Api("http://example.com:5100")))).Status);
        Assert.Empty(host.Requests);
    }

    public enum Hello
    {
        Proves,
        Missing,
        Wrong,
        ProvesThenCloses,
        Stalls,
    }

    public enum Found
    {
        Says,
        Silent,
        Refuses,
        NotAnObject,
        Lies,
        Closes,
        Several,
    }

    internal sealed record Seen(string Method, string Path, string Connection, string? Authorization, string? Cookie, string? Antiforgery, string Body);

    /// <summary>A Host on a real loopback port: its operations' hello as the run's would answer it (or not), and its /ops.</summary>
    internal sealed class FakeHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FakeHost(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public ConcurrentQueue<Seen> Requests { get; } = new();

        public static async Task<FakeHost> StartAsync(string token, Hello hello, Func<HttpContext, Task>? ops, string path = "/ops", Found found = Found.Says)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            FakeHost? self = null;
            app.Use(async (http, next) =>
            {
                using var reader = new StreamReader(http.Request.Body);
                var body = await reader.ReadToEndAsync(http.RequestAborted);
                self!.Requests.Enqueue(new Seen(http.Request.Method, http.Request.Path, http.Connection.Id, Header(http, "Authorization"), Header(http, "Cookie"),
                    Header(http, DevCollector.Antiforgery), body));
                await next(http);
            });
            app.MapMethods(path, [DevReplay.HelloMethod], async (string c, HttpContext http) =>
            {
                if (hello == Hello.ProvesThenCloses)
                {
                    http.Response.Headers.Connection = "close";
                }
                if (hello == Hello.Stalls)
                {
                    await Task.Delay(Timeout.Infinite, http.RequestAborted);
                }
                return hello == Hello.Missing ? Results.NotFound()
                    : Results.Json(new { proof = hello == Hello.Wrong ? "nope" : DevReplay.OperationsHello(token, c, http.Request.Host.Value!, http.Request.Path) });
            });
            if (found is not Found.Silent)
            {
                app.MapMethods("/", [DevReplay.PathsMethod], (string c, HttpContext http) =>
                {
                    string[] paths = found == Found.Several ? [path, "/v2/ops"] : [path];
                    if (found == Found.Closes)
                    {
                        http.Response.Headers.Connection = "close";
                    }
                    return found == Found.Refuses ? Results.Unauthorized()
                        : found == Found.NotAnObject ? Results.Json(Array.Empty<string>())
                        : Results.Json(new { paths, proof = DevReplay.OperationsPaths(found == Found.Lies ? "another" : token, c, http.Request.Host.Value!, paths) });
                });
            }
            app.MapGet(path, () => Results.Json(new[] { new { name = "notes.create" } }));
            if (ops is null)
            {
                app.MapPost(path + "/{name}", () => Results.Json(new { created = true }, statusCode: StatusCodes.Status201Created));
            }
            else
            {
                app.MapPost(path + "/{name}", ops);
            }
            await app.StartAsync();
            var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            self = new FakeHost(app, url);
            return self;
        }

        private static string? Header(HttpContext http, string name) => http.Request.Headers.TryGetValue(name, out var v) ? v.ToString() : null;

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    /// <summary>Through the collector from a browser: only a session's own change, from its origin, reaches the Host.</summary>
    [Fact]
    public async Task From_a_browser_only_its_sessions_change_from_its_origin_reaches_the_Host()
    {
        var root = Directory.CreateTempSubdirectory("levee-playground-").FullName;
        try
        {
            await using var collector = await DevCollector.StartAsync(root, new DevRun(root), Ct);
            // The Host proves the credential the collector's run hands it, as one dev started would.
            await using var host = await FakeHost.StartAsync(DevCollector.HostCredential(collector.Token, "one", "/app/Api/Api.csproj"), Hello.Proves, null);
            collector.Run.Add(Run(Api(host.Url))[0]);
            using var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = collector.Url };
            var browser = $"{collector.BrowserHost}:{collector.Port}";
            async Task<(string Cookie, string Antiforgery)> SessionAsync()
            {
                using var mint = new HttpRequestMessage(HttpMethod.Post, "launch");
                mint.Headers.Authorization = new AuthenticationHeaderValue("Bearer", collector.Token);
                var url = new Uri(JsonNode.Parse(await (await http.SendAsync(mint, Ct)).Content.ReadAsStringAsync(Ct))!["url"]!.GetValue<string>());
                using var redeem = new HttpRequestMessage(HttpMethod.Get, url.AbsolutePath.TrimStart('/'));
                redeem.Headers.Host = browser;
                var cookie = (await http.SendAsync(redeem, Ct)).Headers.GetValues("Set-Cookie").Single().Split(';')[0].Split('=', 2)[1];
                using var session = new HttpRequestMessage(HttpMethod.Get, "session");
                session.Headers.Host = browser;
                session.Headers.Add("Cookie", $"{DevCollector.Cookie}={cookie}");
                return (cookie, JsonNode.Parse(await (await http.SendAsync(session, Ct)).Content.ReadAsStringAsync(Ct))!["antiforgery"]!.GetValue<string>());
            }
            var (cookie, antiforgery) = await SessionAsync();
            var (_, another) = await SessionAsync();
            async Task<HttpStatusCode> PlayAsync(string? origin, string? token)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "playground")
                {
                    Content = new StringContent("""{"operation":"notes.create","input":{},"claims":[{"name":"sub","value":"ada"}]}""", Encoding.UTF8, "application/json"),
                };
                request.Headers.Host = browser;
                request.Headers.Add("Cookie", $"{DevCollector.Cookie}={cookie}");
                if (origin is not null)
                {
                    request.Headers.Add("Origin", origin);
                }
                if (token is not null)
                {
                    request.Headers.Add(DevCollector.Antiforgery, token);
                }
                return (await http.SendAsync(request, Ct)).StatusCode;
            }

            Assert.Equal(HttpStatusCode.Forbidden, await PlayAsync("http://evil.localhost:1", antiforgery));
            Assert.Equal(HttpStatusCode.Forbidden, await PlayAsync(collector.BrowserOrigin, another));
            Assert.Equal(HttpStatusCode.Forbidden, await PlayAsync(collector.BrowserOrigin, null));
            Assert.Empty(host.Requests);
            Assert.Equal(HttpStatusCode.OK, await PlayAsync(collector.BrowserOrigin, antiforgery));
            Assert.Equal([$"{DevReplay.PathsMethod} /", $"{DevReplay.HelloMethod} /ops", "POST /ops/notes.create"], host.Requests.Select(r => $"{r.Method} {r.Path}"));
            Assert.All(host.Requests, r => Assert.Null(r.Cookie));
            Assert.All(host.Requests, r => Assert.Null(r.Antiforgery));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
