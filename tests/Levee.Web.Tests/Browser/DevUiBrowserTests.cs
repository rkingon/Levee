extern alias cli;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using cli::Levee.Cli;
using Microsoft.Playwright;

namespace Levee.Web.Tests.Browser;

/// <summary>
/// dev ui in a real browser, opened through its launch URL on the collector's own origin: a delivery's HTML renders in its
/// frame and does nothing else (no script, no request out, no navigation of the page), a code shows only when asked for and
/// only its own, and Mermaid draws under the page's policy with nothing reached but the collector. Chromium alone: skipped
/// where it isn't installed, unless <c>LEVEE_BROWSERS=required</c>.
/// </summary>
[Trait("Category", "Browser")]
public sealed class DevUiBrowserTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-ui-browser-").FullName;
    private DevCollector _collector = null!;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct);

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }
        _playwright?.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<IBrowser> ChromiumAsync()
    {
        try
        {
            _playwright = await Playwright.CreateAsync();
            return _browser = await _playwright.Chromium.LaunchAsync();
        }
        catch (PlaywrightException e) when (Environment.GetEnvironmentVariable("LEVEE_BROWSERS") != "required" && e.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            Assert.Skip($"Playwright's chromium isn't installed here. Install it with `pwsh {Path.Combine(AppContext.BaseDirectory, "playwright.ps1")} install chromium`.");
            throw;
        }
    }

    private static JsonObject Send(string id, string? html, bool codeBearing = false, string text = "Hello.")
    {
        var send = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dev", "send.v1.json")))!.AsObject();
        send["id"] = id;
        send["html"] = html;
        send["text"] = text;
        send["codeBearing"] = codeBearing;
        return send;
    }

    private async Task IngestAsync(params JsonObject[] sends)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = _collector.Url };
        using var request = new HttpRequestMessage(HttpMethod.Post, cli::Levee.DevShapes.SendsIngest.TrimStart('/'))
        {
            Content = new StringContent(new JsonArray([.. sends]).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
        Assert.Equal(HttpStatusCode.Accepted, (await http.SendAsync(request, Ct)).StatusCode);
    }

    /// <summary>A page signed in through a launch URL, every request off the collector's origin aborted and kept.</summary>
    private async Task<(IPage Page, ConcurrentQueue<string> Outside, ConcurrentQueue<string> Console)> OpenAsync()
    {
        var context = await (await ChromiumAsync()).NewContextAsync();
        var outside = new ConcurrentQueue<string>();
        await context.RouteAsync("**/*", async route =>
        {
            if (new Uri(route.Request.Url).Host == _collector.BrowserHost)
            {
                await route.ContinueAsync();
            }
            else
            {
                outside.Enqueue(route.Request.Url);
                await route.AbortAsync();
            }
        });
        var page = await context.NewPageAsync();
        var console = new ConcurrentQueue<string>();
        page.Console += (_, message) => console.Enqueue(message.Text);
        await page.GotoAsync(_collector.Launch());
        await page.WaitForSelectorAsync("nav a");
        return (page, outside, console);
    }

    [Fact]
    public async Task A_deliverys_html_shows_in_its_frame_and_does_nothing_else()
    {
        const string Hostile = """
            <p id="hello">Hello from the inbox</p>
            <script>window.ran = true; parent.document.title = 'taken'; fetch('http://example.com/x');</script>
            <img src="http://example.com/pixel.png">
            <a id="away" href="http://example.com/" target="_top">away</a>
            <form action="http://example.com/" target="_top"><button id="post">post</button></form>
            """;
        await IngestAsync(Send("hostile", Hostile));
        var (page, outside, _) = await OpenAsync();

        await page.GotoAsync($"{_collector.BrowserOrigin}/#/inbox/hostile");
        var frame = page.FrameLocator("iframe.send");
        // What the frame is for, first: else every assertion after it passes on a frame that never loaded.
        await Assertions.Expect(frame.Locator("#hello")).ToHaveTextAsync("Hello from the inbox");
        await frame.Locator("#away").ClickAsync();
        await frame.Locator("#post").ClickAsync();
        await page.WaitForTimeoutAsync(500);

        Assert.Equal("Levee dev", await page.TitleAsync());
        Assert.StartsWith(_collector.BrowserOrigin, page.Url, StringComparison.Ordinal);
        Assert.Empty(outside);
        Assert.Equal("undefined", await page.EvaluateAsync<string>("() => typeof window.ran"));

        var direct = await page.GotoAsync($"{_collector.BrowserOrigin}/sends/hostile/html");
        Assert.StartsWith("sandbox;", (await direct!.AllHeadersAsync())["content-security-policy"], StringComparison.Ordinal);
        Assert.Equal("undefined", await page.EvaluateAsync<string>("() => typeof window.ran"));
        Assert.Empty(outside);
    }

    [Fact]
    public async Task A_code_shows_only_when_asked_for_and_only_its_own()
    {
        await IngestAsync(Send("first", null, codeBearing: true, text: "Your code is 111111."),
            Send("second", null, codeBearing: true, text: "Your code is 222222."));
        var (page, _, _) = await OpenAsync();

        await page.GotoAsync($"{_collector.BrowserOrigin}/#/inbox/first");
        await page.GetByRole(AriaRole.Button, new() { Name = "Show the code" }).WaitForAsync();
        Assert.DoesNotContain("111111", await page.ContentAsync(), StringComparison.Ordinal);

        await page.GetByRole(AriaRole.Button, new() { Name = "Show the code" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Your code is 111111.")).ToBeVisibleAsync();
        Assert.DoesNotContain("222222", await page.ContentAsync(), StringComparison.Ordinal);
        Assert.Equal(0, await page.Locator("iframe").CountAsync());
    }

    [Fact]
    public async Task A_view_left_before_its_answer_came_never_replaces_the_next()
    {
        var (page, _, _) = await OpenAsync();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        static bool Left(string url) => url.Contains("/traces?", StringComparison.Ordinal) && url.Contains("status=refused", StringComparison.Ordinal);
        page.RequestFinished += (_, request) => { if (Left(request.Url)) settled.TrySetResult(); };
        page.RequestFailed += (_, request) => { if (Left(request.Url)) settled.TrySetResult(); };
        await page.RouteAsync(u => Left(u), async r =>
        {
            reached.TrySetResult();
            await held.Task;
            try
            {
                await r.ContinueAsync();
            }
            catch (PlaywrightException)
            {
                // The page aborted it: what the view does.
            }
        });

        await page.EvaluateAsync("location.hash = '#/traces?refused=1'");
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await page.EvaluateAsync("location.hash = '#/playground'");
        await Assertions.Expect(page.Locator("#main h1")).ToHaveTextAsync("Playground");
        held.SetResult();
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Its answer, had it been read, is rendered within a few frames of arriving.
        await page.WaitForTimeoutAsync(500);

        Assert.Equal(["Playground"], await page.Locator("#main h1").AllInnerTextsAsync());
    }

    /// <summary>A Host dev runs in Development the page can call, listed at a port nothing answers on.</summary>
    private void Callable() => _collector.Run.Add(new DevLaunch("one", DevProcess.Current,
        [new DevRunnable("Api", "/app/Api/Api.csproj", Web: false, Listens: true, SignsIn: false, Development: true, Url: "http://127.0.0.1:9")]));

    [Fact]
    public async Task The_playground_untouched_lists_the_catalog_as_anyone()
    {
        Callable();
        var (page, _, _) = await OpenAsync();

        await page.GotoAsync($"{_collector.BrowserOrigin}/#/playground");
        await page.GetByRole(AriaRole.Button, new() { Name = "List what this caller may run" }).ClickAsync();

        // The collector took the call as anyone and went to the Host, which isn't there: no claim was refused.
        await Assertions.Expect(page.GetByText("nothing was sent", new() { Exact = false })).ToBeVisibleAsync();
        Assert.DoesNotContain("Each claim has a name and a value", await page.ContentAsync(), StringComparison.Ordinal);
    }

    /// <summary>The playground run once with <paramref name="input"/>, the Host's answer <paramref name="answered"/>: the page, and what it sent.</summary>
    private async Task<(IPage Page, string Sent)> PlayAsync(string input, string answered)
    {
        Callable();
        var (page, _, _) = await OpenAsync();
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/playground", async route =>
        {
            sent.TrySetResult(route.Request.PostData ?? "");
            await route.FulfillAsync(new()
            {
                Status = 200,
                ContentType = "application/json",
                Body = new JsonObject { ["host"] = "Api", ["operation"] = "notes.get", ["status"] = 200, ["body"] = answered, ["truncated"] = false }.ToJsonString(),
            });
        });

        await page.GotoAsync($"{_collector.BrowserOrigin}/#/playground?operation=notes.get");
        await page.GetByPlaceholder("sub").FillAsync("sub");
        await page.GetByPlaceholder("value").FillAsync("ada");
        await page.GetByPlaceholder("{ }").FillAsync(input);
        await page.GetByRole(AriaRole.Button, new() { Name = "Run", Exact = true }).ClickAsync();
        return (page, await sent.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task The_playground_sends_an_input_and_shows_an_answer_as_each_was_written()
    {
        // Past 2^53: through a JS number it would go as ...992, another id.
        var (page, sent) = await PlayAsync("""{"id": 9007199254740993}""", """{"id":9007199254740993}""");

        var asked = JsonNode.Parse(sent)!;
        Assert.Equal("9007199254740993", asked["input"]!["id"]!.ToJsonString());
        Assert.Equal("notes.get", asked["operation"]!.GetValue<string>());
        Assert.Equal("ada", asked["claims"]![0]!["value"]!.GetValue<string>());
        // The answer's id as the Host sent it, indented.
        await Assertions.Expect(page.Locator("pre")).ToHaveTextAsync("{\n  \"id\": 9007199254740993\n}");
    }

    [Fact]
    public async Task An_answer_nested_past_what_the_pane_indents_is_shown_as_sent()
    {
        // Indented, 1500 levels would run to megabytes of spaces.
        var deep = new string('[', 1500) + new string(']', 1500);

        var (page, _) = await PlayAsync("{}", deep);

        await Assertions.Expect(page.Locator("pre")).ToHaveTextAsync(deep);
    }

    [Fact]
    public async Task A_call_shows_the_role_each_statement_ran_as_and_a_recordings_answer_as_replayed()
    {
        const string Id = "0190a3c4d5e6f708192a3b4c5d6e7f90";
        var at = DateTimeOffset.UtcNow;
        _collector.Traces.Add(new cli::Levee.DevTrace(Id, null, null, null, "notes.create", cli::Levee.DevCallKind.Operation, "http",
            new cli::Levee.DevPrincipal("ada", cli::Levee.DevPrincipalKind.Member, "acme"), at, 5,
            [
                new(cli::Levee.DevStepName.Provider, at, 1, null, new cli::Levee.DevProviderCall("Zips", "lookup", cli::Levee.DevDisposition.Captured, 200) { Replayed = true }),
                new(cli::Levee.DevStepName.Provider, at, 1, null, new cli::Levee.DevProviderCall("Mail", "send", cli::Levee.DevDisposition.Captured, 200)),
            ],
            [new cli::Levee.DevSql("select ?", 1, 1) { Role = "notes_app" }, new cli::Levee.DevSql("select ?", 1, 1)], [],
            new cli::Levee.DevOutcome(cli::Levee.DevStatus.Ok, null, null, null, null)));
        var (page, _, _) = await OpenAsync();
        // The list the page opens on, rendered first, so it can't land over the call.
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Traces" })).ToBeVisibleAsync();

        await page.GotoAsync($"{_collector.BrowserOrigin}/#/traces/{Id}");

        await Assertions.Expect(page.GetByText("Zips.lookup replayed 200")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Mail.send captured 200")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText(", as notes_app")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Mermaid_draws_under_the_pages_policy_from_the_tools_own_copy()
    {
        var (page, outside, console) = await OpenAsync();

        var drawn = await page.EvaluateAsync<string>("""
            async () => {
              await new Promise((loaded, failed) => {
                const script = document.createElement('script');
                script.src = '/ui/mermaid.min.js';
                script.onload = loaded;
                script.onerror = failed;
                document.head.append(script);
              });
              mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', htmlLabels: false, flowchart: { htmlLabels: false } });
              const { svg } = await mermaid.render('probe', 'flowchart LR\n  a["notes.create"] --> b[("notes")]');
              const parsed = new DOMParser().parseFromString(svg, 'image/svg+xml');
              return parsed.getElementsByTagName('parsererror').length === 0 ? parsed.documentElement.nodeName : 'parsererror';
            }
            """);

        Assert.Equal("svg", drawn);
        Assert.Empty(outside);
        Assert.DoesNotContain(console, m => m.Contains("Content Security Policy", StringComparison.Ordinal));
    }
}
