using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Levee.Cli.Tests;

/// <summary>
/// dev ui as the collector serves it: its page and files from the tool itself, behind the run's token, the page held to a
/// policy that runs only the tool's own scripts, and a delivery's HTML served apart, inert, framed only by the page.
/// </summary>
public sealed class DevUiTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-ui-").FullName;
    private DevCollector _collector = null!;
    private HttpClient _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct);
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = _collector.Url };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<HttpResponseMessage> GetAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path.TrimStart('/'));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
        return await _http.SendAsync(request, Ct);
    }

    private async Task IngestAsync(params JsonObject[] sends)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, DevShapes.SendsIngest.TrimStart('/'))
        {
            Content = new StringContent(new JsonArray([.. sends]).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
        Assert.Equal(HttpStatusCode.Accepted, (await _http.SendAsync(request, Ct)).StatusCode);
    }

    internal static JsonObject Send(string id, string? html, bool codeBearing = false, string to = "ada@example.com", string text = "Hello.")
    {
        var send = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dev", "send.v1.json")))!.AsObject();
        send["id"] = id;
        send["html"] = html;
        send["text"] = text;
        send["codeBearing"] = codeBearing;
        send["to"] = new JsonArray(to);
        return send;
    }

    [Fact]
    public async Task The_page_runs_only_the_tools_own_scripts_and_is_framed_by_nothing()
    {
        var page = await GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        var policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Equal(DevUi.PagePolicy, policy);
        Assert.Contains("script-src 'self';", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.Equal("DENY", Assert.Single(page.Headers.GetValues("X-Frame-Options")));
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("src=\"/ui/app.js\"", html, StringComparison.Ordinal);
        // Nothing fetched from anywhere but the collector: Mermaid is the tool's own copy.
        Assert.DoesNotContain("http", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("app.js", "text/javascript")]
    [InlineData("app.css", "text/css")]
    [InlineData("mermaid.min.js", "text/javascript")]
    public async Task Each_file_of_the_page_is_the_tools_own(string file, string type)
    {
        var served = await GetAsync($"/ui/{file}");

        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(type, served.Content.Headers.ContentType!.MediaType);
        Assert.True((await served.Content.ReadAsByteArrayAsync(Ct)).Length > 0);
        Assert.Equal("nosniff", Assert.Single(served.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task The_playground_says_a_Development_token_is_read_only_by_a_Host_that_registers_its_authentication()
    {
        // A Host on API keys alone registers none.
        var script = await (await GetAsync("/ui/app.js")).Content.ReadAsStringAsync(Ct);

        Assert.Contains("which a Host reads where it registers AddLeveeDevelopment()", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("nope.js")]
    [InlineData("..%2Fapp.js")]
    public async Task Nothing_else_is_served_as_the_pages(string file)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/ui/{file}")).StatusCode);
    }

    [Fact]
    public async Task The_mermaid_it_serves_is_the_sites_version()
    {
        // The site's lockfile pins the Mermaid the docs draw with; the UI's copy is that one.
        var lockfile = JsonNode.Parse(File.ReadAllText(Path.Combine(Repository(), "site", "package-lock.json")))!;
        var version = lockfile["packages"]!["node_modules/mermaid"]!["version"]!.GetValue<string>();
        var served = await (await GetAsync("/ui/mermaid.min.js")).Content.ReadAsStringAsync(Ct);

        Assert.Contains($"\"{version}\"", served, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deliverys_html_is_served_inert_and_framed_only_by_the_page()
    {
        await IngestAsync(Send("plain", "<p>Hello</p><script>parent.x = 1</script>"));

        var html = await GetAsync("/sends/plain/html");

        Assert.Equal(HttpStatusCode.OK, html.StatusCode);
        Assert.Equal("text/html", html.Content.Headers.ContentType!.MediaType);
        var policy = Assert.Single(html.Headers.GetValues("Content-Security-Policy"));
        Assert.Equal(DevUi.SendPolicy, policy);
        Assert.StartsWith("sandbox;", policy, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'self'", policy, StringComparison.Ordinal);
        Assert.Equal("SAMEORIGIN", Assert.Single(html.Headers.GetValues("X-Frame-Options")));
        Assert.True(html.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", Assert.Single(html.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("nosniff", Assert.Single(html.Headers.GetValues("X-Content-Type-Options")));
        // Every other answer stays unframeable.
        Assert.Equal("DENY", Assert.Single((await GetAsync("/sends/plain")).Headers.GetValues("X-Frame-Options")));
    }

    [Theory]
    [InlineData("coded")]
    [InlineData("textonly")]
    [InlineData("gone")]
    public async Task A_code_bearing_delivery_or_one_without_html_has_none_served(string id)
    {
        await IngestAsync(Send("coded", "<p>Your code is 123456</p>", codeBearing: true), Send("textonly", null));

        var html = await GetAsync($"/sends/{id}/html");

        Assert.Equal(HttpStatusCode.NotFound, html.StatusCode);
        Assert.DoesNotContain("123456", await html.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal("DENY", Assert.Single(html.Headers.GetValues("X-Frame-Options")));
        Assert.False(html.Headers.Contains("Content-Security-Policy") && html.Headers.GetValues("Content-Security-Policy").Single() == DevUi.SendPolicy);
    }

    internal static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Levee.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("The tests run outside the repository.");
    }
}
