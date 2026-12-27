using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee dev signin</c>'s side of the dev provider: the collector's one armed identity, which the CLI (or the UI's
/// session) arms and only a Host's bearer takes, once, while it fits and is live; and the web and client the verb names.
/// </summary>
[Collection(nameof(ProcessEnvironmentAlone))]
public sealed class DevSignInTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-signin-").FullName;
    private readonly DevRun _run;
    private DevCollector _collector = null!;
    private HttpClient _http = null!;

    public DevSignInTests() => _run = new DevRun(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _collector = await DevCollector.StartAsync(_root, _run, Ct);
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = _collector.Url };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body, bool bearer = true, string? origin = null, string? token = null)
    {
        // The CLI's own writer: an arm the route reads is one dotnet levee dev signin can send.
        using var request = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/')) { Content = DevClient.JsonContent(body) };
        if (bearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _collector.Token);
        }
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        return await _http.SendAsync(request, Ct);
    }

    private async Task<string?> TakenAsync(string scheme, string? partition = null, string? client = "site")
    {
        using var taken = await PostAsync(DevShapes.SignInTake, new DevSignInTake(scheme, partition, client));
        return taken.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(await taken.Content.ReadAsStringAsync(Ct))!["as"]!.GetValue<string>() : null;
    }

    [Fact]
    public async Task An_armed_identity_is_taken_once_by_the_first_ask_it_fits()
    {
        using var armed = await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", "google", null, "site"));

        Assert.Equal(HttpStatusCode.OK, armed.StatusCode);
        Assert.Null(await TakenAsync("acme-sso"));
        Assert.Equal("ada@example.com", await TakenAsync("google"));
        Assert.Null(await TakenAsync("google"));
    }

    [Fact]
    public async Task An_arm_held_to_a_tenant_or_a_client_fits_only_its_own()
    {
        using var _ = await PostAsync(DevShapes.SignInArm, new DevSignInArm("grace", null, "acme", "console"));

        Assert.Null(await TakenAsync("sso", "globex", "console"));
        Assert.Null(await TakenAsync("sso", "acme", "admin"));
        Assert.Null(await TakenAsync("sso", "acme", null));
        Assert.Equal("grace", await TakenAsync("sso", "acme", "console"));
    }

    [Fact]
    public async Task The_latest_arm_replaces_the_one_before_and_one_disarmed_is_taken_by_none()
    {
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, "site")))
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("grace@example.com", null, null, "site")))
        {
            Assert.Equal("grace@example.com", await TakenAsync("google"));
        }
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, "site")))
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, DevShapes.SignInArm.TrimStart('/'));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
            Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(request, Ct)).StatusCode);
        }

        Assert.Null(await TakenAsync("google"));
    }

    [Fact]
    public void An_arm_past_its_two_minutes_fits_nothing()
    {
        var time = new Shifted();
        var arming = new DevSignInArming(time);
        arming.Arm(new DevSignInArm("ada@example.com", null, null, "site"));

        time.Shift = DevSignInArming.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Null(arming.Take(new DevSignInTake("google", null, null)));
        Assert.Null(arming.Armed());
    }

    [Theory]
    [InlineData("""{"v":1,"as":""}""")]
    [InlineData("""{"v":1,"as":"ada\nexample"}""")]
    [InlineData("""{"as":"ada@example.com"}""")]
    [InlineData("""{"v":1}""")]
    public async Task An_arm_naming_no_one_on_one_line_or_of_no_version_is_refused(string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, DevShapes.SignInArm.TrimStart('/')) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_arm_that_isnt_one_is_answered_with_one_that_is_its_client_in_it()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, DevShapes.SignInArm.TrimStart('/')) { Content = new StringContent("""{"v":1}""", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);

        var message = JsonNode.Parse(await (await _http.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>();

        Assert.Contains("\"client\": \"<the web's Identity:ClientId>\"", message, StringComparison.Ordinal);
    }

    private async Task<string?> ApprovedAsync(string scheme, string? challenge, string? client = "app")
    {
        using var taken = await PostAsync(DevShapes.SignInTake, new DevSignInTake(scheme, null, client) { Challenge = challenge });
        return taken.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(await taken.Content.ReadAsStringAsync(Ct))!["as"]!.GetValue<string>() : null;
    }

    [Fact]
    public async Task An_approval_is_taken_only_by_the_sign_in_whose_code_it_names_and_an_arm_by_none_that_names_one()
    {
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, null) { Challenge = "abcd-efgh" }))
        {
            Assert.Null(await TakenAsync("google", client: "app"));
            Assert.Null(await ApprovedAsync("google", "ABCDEFGX"));
            Assert.Equal("ada@example.com", await ApprovedAsync("google", "ABCDEFGH"));
        }
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("grace@example.com", null, null, "app")))
        {
            Assert.Null(await ApprovedAsync("google", "ABCDEFGH"));
            Assert.Equal("grace@example.com", await TakenAsync("google", client: "app"));
        }
    }

    [Theory]
    [InlineData("----")]
    [InlineData("abc")]
    [InlineData("ABCDEFG1")]
    public async Task An_arm_whose_challenge_isnt_a_pages_code_is_refused_and_keeps_the_one_before(string challenge)
    {
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, null) { Challenge = "ABCD-EFGH" }))
        using (var refused = await PostAsync(DevShapes.SignInArm, new DevSignInArm("mallory@example.com", null, null, null) { Challenge = challenge }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal("ada@example.com", await ApprovedAsync("google", "ABCDEFGH"));
    }

    [Fact]
    public async Task The_cli_approves_a_page_by_its_code_with_no_web_running_and_opens_nothing()
    {
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile(_collector.Url.ToString(), _collector.BrowserOrigin, _collector.Token, DevProcess.Current));
        var said = new StringWriter();
        var opened = new List<string>();

        await DevVerbs.SignInAsync(Args.Parse(["signin", "--challenge", "abcd-efgh", "--as", "ada@example.com"]), _root, said, Ct, (url, _) => opened.Add(url));
        var unfit = await Assert.ThrowsAsync<CliException>(() => DevVerbs.SignInAsync(Args.Parse(["signin", "--challenge", "abc1", "--as", "ada@example.com"]), _root,
            TextWriter.Null, Ct, (_, _) => { }));

        Assert.Empty(opened);
        Assert.Contains("The sign-in whose page shows abcd-efgh signs in as ada@example.com once Continue is tapped there", said.ToString(), StringComparison.Ordinal);
        Assert.Equal("ada@example.com", await ApprovedAsync("google", "ABCDEFGH", client: null));
        Assert.Contains("isn't a code the dev provider's page shows", unfit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_arm_held_to_no_client_is_refused_and_the_cli_arms_none_it_cant_hold_to_one()
    {
        using var unheld = await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, null));
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile(_collector.Url.ToString(), _collector.BrowserOrigin, _collector.Token, DevProcess.Current));
        // Its client in user secrets or the environment, which the CLI can't read: no appsettings names it.
        _run.Add(new DevLaunch("l1", DevProcess.Current, [new DevRunnable("Site", Path.Combine(_root, "Site", "Site.csproj"), Web: true, Listens: true, SignsIn: false,
            Development: true, Url: "http://localhost:5101")]));

        var refused = await Assert.ThrowsAsync<CliException>(() => DevVerbs.SignInAsync(Args.Parse(["signin", "--as", "ada@example.com", "--no-browser"]), _root,
            TextWriter.Null, Ct, (_, _) => { }));

        Assert.Equal(HttpStatusCode.BadRequest, unheld.StatusCode);
        Assert.Contains("so nothing was armed. Fix: dotnet levee dev signin Site --as ada@example.com --client <your-web-client-id>.", refused.Message, StringComparison.Ordinal);
        using var armed = new HttpRequestMessage(HttpMethod.Get, DevShapes.SignInArm.TrimStart('/'));
        armed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.SendAsync(armed, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_Host_that_signs_people_in_takes_with_its_own_credential_and_one_that_signs_no_one_in_takes_nothing()
    {
        var identity = new DevRunnable("Identity", "/app/Identity/Identity.csproj", Web: false, Listens: true, SignsIn: true, Development: true, Url: "http://localhost:5100");
        var worker = new DevRunnable("Worker", "/app/Worker/Worker.csproj", Web: false, Listens: false, SignsIn: false, Development: true, Url: null);
        _run.Add(new DevLaunch("l1", DevProcess.Current, [identity, worker], OwnCredentials: true));
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, "site")))
        {
        }

        using var refused = await PostAsync(DevShapes.SignInTake, new DevSignInTake("google", null, "site"), token: DevCollector.HostCredential(_collector.Token, "l1", worker.Project));
        using var taken = await PostAsync(DevShapes.SignInTake, new DevSignInTake("google", null, "site"), token: DevCollector.HostCredential(_collector.Token, "l1", identity.Project));
        using var again = await PostAsync(DevShapes.SignInTake, new DevSignInTake("google", null, "site"), token: DevCollector.HostCredential(_collector.Token, "l1", identity.Project));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("ada@example.com", JsonNode.Parse(await taken.Content.ReadAsStringAsync(Ct))!["as"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task A_take_from_a_browsers_session_is_refused_and_takes_nothing()
    {
        using (await PostAsync(DevShapes.SignInArm, new DevSignInArm("ada@example.com", null, null, "site")))
        {
        }
        var launch = new Uri(JsonNode.Parse(await (await PostAsync("/launch", new { })).Content.ReadAsStringAsync(Ct))!["url"]!.GetValue<string>());
        using var redeem = new HttpRequestMessage(HttpMethod.Get, launch.AbsolutePath.TrimStart('/'));
        redeem.Headers.Host = $"{_collector.BrowserHost}:{_collector.Port}";
        var cookie = (await _http.SendAsync(redeem, Ct)).Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        using var take = new HttpRequestMessage(HttpMethod.Post, DevShapes.SignInTake.TrimStart('/'))
        {
            Content = new StringContent("""{"v":1,"scheme":"google"}""", Encoding.UTF8, "application/json"),
        };
        take.Headers.Host = $"{_collector.BrowserHost}:{_collector.Port}";
        take.Headers.Add("Cookie", cookie);
        take.Headers.Add("Origin", _collector.BrowserOrigin);

        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(take, Ct)).StatusCode);
        Assert.Equal("ada@example.com", await TakenAsync("google"));
    }

    [Fact]
    public async Task No_browser_prints_the_ui_and_sign_in_urls_and_opens_neither_which_are_opened_otherwise()
    {
        List<string> opened = [];
        void Open(string url, TextWriter _) => opened.Add(url);
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile(_collector.Url.ToString(), _collector.BrowserOrigin, _collector.Token, DevProcess.Current));
        // The client dev read from how it started the web.
        _run.Add(new DevLaunch("l1", DevProcess.Current, [new DevRunnable("Site", Path.Combine(_root, "Site", "Site.csproj"), Web: true, Listens: true, SignsIn: false,
            Development: true, Url: "http://localhost:5101", Client: "site")]));
        using var ui = new StringWriter();
        using var signIn = new StringWriter();

        await DevVerbs.UiAsync(Args.Parse(["ui", "--no-browser"]), _root, ui, Ct, Open);
        await DevVerbs.SignInAsync(Args.Parse(["signin", "--as", "ada@example.com", "--no-browser"]), _root, signIn, Ct, Open);
        var unopened = opened.Count;
        await DevVerbs.UiAsync(Args.Parse(["ui"]), _root, TextWriter.Null, Ct, Open);
        await DevVerbs.SignInAsync(Args.Parse(["signin", "--as", "grace@example.com", "--client", "site"]), _root, TextWriter.Null, Ct, Open);

        Assert.StartsWith($"Open {_collector.BrowserOrigin}/launch/", ui.ToString(), StringComparison.Ordinal);
        Assert.Contains("Open Site's sign-in at http://localhost:5101/sign-in:", signIn.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, unopened);
        Assert.Equal(2, opened.Count);
        Assert.StartsWith($"{_collector.BrowserOrigin}/launch/", opened[0], StringComparison.Ordinal);
        Assert.Equal("http://localhost:5101/sign-in", opened[1]);
    }

    [Fact]
    public void The_web_is_the_one_named_or_the_only_one_and_a_name_it_doesnt_run_lists_those_it_does()
    {
        var run = JsonDocument.Parse("""
            {"launches":[{"runnables":[
              {"name":"Api","project":"/app/Api/Api.csproj","web":false,"url":"http://localhost:5100"},
              {"name":"Site","project":"/app/Site/Site.csproj","web":true,"url":"http://localhost:5101","client":"site"},
              {"name":"Admin","project":"/app/Admin/Admin.csproj","web":true}]}]}
            """).RootElement;
        var alone = JsonDocument.Parse("""{"launches":[{"runnables":[{"name":"Site","project":"/app/Site/Site.csproj","web":true,"url":"http://localhost:5101"}]}]}""").RootElement;

        Assert.Equal(("Site", "http://localhost:5101", "/app/Site/Site.csproj", "site"), DevVerbs.Web(run, "site"));
        Assert.Equal(("Site", "http://localhost:5101", "/app/Site/Site.csproj", (string?)null), DevVerbs.Web(alone, null));
        Assert.Contains("runs Site, Admin", Assert.Throws<CliException>(() => DevVerbs.Web(run, null)).Message, StringComparison.Ordinal);
        Assert.Contains("runs no web Api: it runs Site, Admin", Assert.Throws<CliException>(() => DevVerbs.Web(run, "Api")).Message, StringComparison.Ordinal);
        Assert.Contains("Admin isn't listening yet", Assert.Throws<CliException>(() => DevVerbs.Web(run, "Admin")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_webs_client_is_the_one_it_runs_as_its_environment_over_its_files_and_none_where_none_is_read()
    {
        var web = Directory.CreateTempSubdirectory("levee-web-").FullName;
        var site = new Dev.Runnable("Site", Path.Combine(web, "Site.csproj"), Web: true);
        string? Development(string name) => name == "ASPNETCORE_ENVIRONMENT" ? "Development" : Environment.GetEnvironmentVariable(name);
        DevRunnable Launched() => Assert.Single(Dev.Launch([site], [], Development).Runnables);
        var before = Environment.GetEnvironmentVariable("Identity__ClientId");
        Environment.SetEnvironmentVariable("Identity__ClientId", null);
        try
        {
            Assert.Null(Launched().Client);
            File.WriteAllText(Path.Combine(web, "appsettings.json"), """{ "Identity": { "ClientId": "stale" } }""");
            Assert.Equal("stale", Launched().Client);
            // The web runs as what its environment says: a file's value under it isn't the one a sign-in is held to.
            Environment.SetEnvironmentVariable("Identity__ClientId", "live");
            Assert.Equal("live", Launched().Client);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Identity__ClientId", before);
            Directory.Delete(web, recursive: true);
        }
    }

    private sealed class Shifted : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
    }
}
