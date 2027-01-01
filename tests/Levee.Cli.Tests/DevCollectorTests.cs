using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Levee.Cli.Tests;

/// <summary>
/// The checkout's collector, as a Host, the CLI and a browser reach it: every route behind the run's token, a browser's
/// changes behind its origin and antiforgery header, and what's kept as a Host's records say.
/// </summary>
public sealed class DevCollectorTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-collector-").FullName;
    private DevCollector _collector = null!;
    private HttpClient _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // A change a later feature maps, with nothing on it but its handler.
        _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct, traces: 3, sends: 3,
            also: [(routes, _) => routes.MapPost("/feature/change", () => Results.Ok())]);
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = _collector.Url };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dev", name));

    private HttpRequestMessage Request(HttpMethod method, string path, bool bearer = true, string? cookie = null, string? origin = null, string? host = null, string? body = null,
        string? token = null)
    {
        var request = new HttpRequestMessage(method, path.TrimStart('/'));
        if (bearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _collector.Token);
        }
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"{DevCollector.Cookie}={cookie}");
        }
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        if (host is not null)
        {
            request.Headers.Host = host;
        }
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        return request;
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        using (request)
        {
            return await _http.SendAsync(request, Ct);
        }
    }

    private string Browser => $"{_collector.BrowserHost}:{_collector.Port}";

    /// <summary>A browser's session, as dev ui's launch URL opens it: its cookie, and its antiforgery token.</summary>
    private async Task<(string Cookie, string Antiforgery)> Session()
    {
        var url = new Uri(JsonNode.Parse(await (await Send(Request(HttpMethod.Post, "/launch"))).Content.ReadAsStringAsync(Ct))!["url"]!.GetValue<string>());
        var redeemed = await Send(Request(HttpMethod.Get, url.AbsolutePath, bearer: false, host: Browser));
        Assert.Equal(HttpStatusCode.Redirect, redeemed.StatusCode);
        var set = Assert.Single(redeemed.Headers.GetValues("Set-Cookie"));
        var cookie = set.Split(';')[0].Split('=', 2)[1];
        var session = await Send(Request(HttpMethod.Get, "/session", bearer: false, cookie: cookie, host: Browser));
        return (cookie, JsonNode.Parse(await session.Content.ReadAsStringAsync(Ct))!["antiforgery"]!.GetValue<string>());
    }

    public static TheoryData<string, string> Routes => new()
    {
        { "GET", "/health" }, { "GET", "/run" }, { "GET", "/traces" }, { "GET", "/traces/x" }, { "GET", "/sends" }, { "GET", "/sends/x" },
        { "GET", "/codes?to=ada@example.com" }, { "GET", "/model" }, { "GET", "/session" }, { "GET", "/" },
        { "POST", "/ingest/traces" }, { "POST", "/ingest/sends" }, { "POST", "/launch" }, { "POST", "/run/launches" }, { "DELETE", "/run/launches/x" },
        { "GET", "/signin/arm" }, { "POST", "/signin/arm" }, { "DELETE", "/signin/arm" }, { "POST", "/signin/take" },
        { "GET", "/ui/app.js" }, { "GET", "/ui/mermaid.min.js" }, { "GET", "/sends/x/html" }, { "POST", "/playground" }, { "POST", "/inbound/replay" },
        { "GET", "/jobs" }, { "GET", "/jobs/1" }, { "POST", "/jobs/1/retry" },
        { "GET", "/standins/acme" }, { "POST", "/standins/acme/scenario" }, { "GET", "/standins/acme/people/ada" }, { "POST", "/standins/acme/people/ada" },
        { "POST", "/standins/acme/reset" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Every_route_refuses_a_request_without_the_runs_token(string method, string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Request(new HttpMethod(method), path, bearer: false, body: method == "GET" ? null : "[]"))).StatusCode);
        var wrong = Request(new HttpMethod(method), path, bearer: false, body: method == "GET" ? null : "[]");
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-the-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(wrong)).StatusCode);
    }

    /// <summary>A Host of a launch of the run, as dev hands it its credential.</summary>
    private string HostCredential(string launch = "one", string project = "/app/Api/Api.csproj", bool web = false, bool development = true, DevProcess? process = null)
    {
        _collector.Run.Add(new DevLaunch(launch, process ?? DevProcess.Current,
            [new DevRunnable(Path.GetFileNameWithoutExtension(project), project, web, true, SignsIn: true, development, "http://localhost:5100")], OwnCredentials: true));
        return DevCollector.HostCredential(_collector.Token, launch, project);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_Hosts_own_credential_reaches_only_what_a_Host_sends(string method, string path)
    {
        var credential = HostCredential();

        var status = (await Send(Request(new HttpMethod(method), path, body: method == "GET" ? null : "[]", token: credential))).StatusCode;

        if (path is DevShapes.TracesIngest or DevShapes.SendsIngest or DevShapes.SignInTake || path.StartsWith(DevShapes.StandIns + "/", StringComparison.Ordinal))
        {
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, status);
        }
    }

    [Fact]
    public async Task One_Hosts_stand_in_state_is_read_by_another_Host_of_the_run()
    {
        var api = HostCredential("one", "/app/Api/Api.csproj");
        var worker = HostCredential("two", "/app/Worker/Worker.csproj");

        var chose = await Send(Request(HttpMethod.Post, "/standins/acme/scenario", body: """{"v":1,"scenario":"rate_limited"}""", token: api));
        var read = JsonSerializer.Deserialize<DevStandIn>(await (await Send(Request(HttpMethod.Get, "/standins/acme", token: worker))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;
        var kept = JsonSerializer.Deserialize<DevStandInKept>(await (await Send(Request(HttpMethod.Post, "/standins/acme/people/ada",
            body: $$"""{"v":1,"state":"{\"step\":2}","generation":"{{read.Generation}}"}""", token: worker))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;
        var person = JsonSerializer.Deserialize<DevStandInPerson>(await (await Send(Request(HttpMethod.Get, "/standins/acme/people/ada", token: api))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;

        Assert.Equal(HttpStatusCode.OK, chose.StatusCode);
        Assert.Equal("rate_limited", read.Scenario);
        Assert.True(kept.Kept);
        Assert.Equal(("""{"step":2}""", read.Generation), (person.State, person.Generation));
    }

    [Fact]
    public async Task A_reset_moves_the_providers_generation_and_a_keep_read_under_the_one_before_is_refused()
    {
        var host = HostCredential();
        var before = JsonSerializer.Deserialize<DevStandIn>(await (await Send(Request(HttpMethod.Get, "/standins/acme", token: host))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;
        await Send(Request(HttpMethod.Post, "/standins/acme/people/ada", body: $$"""{"v":1,"state":"old","generation":"{{before.Generation}}"}""", token: host));

        var reset = JsonSerializer.Deserialize<DevStandIn>(await (await Send(Request(HttpMethod.Post, "/standins/acme/reset", body: """{"v":1,"person":"ada"}""", token: host)))
            .Content.ReadAsStringAsync(Ct), DevJson.Wire)!;
        var stale = JsonSerializer.Deserialize<DevStandInKept>(await (await Send(Request(HttpMethod.Post, "/standins/acme/people/ada",
            body: $$"""{"v":1,"state":"old","generation":"{{before.Generation}}"}""", token: host))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;
        var person = JsonSerializer.Deserialize<DevStandInPerson>(await (await Send(Request(HttpMethod.Get, "/standins/acme/people/ada", token: host))).Content.ReadAsStringAsync(Ct), DevJson.Wire)!;

        Assert.NotEqual(before.Generation, reset.Generation);
        Assert.False(stale.Kept);
        Assert.Null(person.State);
        // The collector's own epoch, so one started again repeats no generation a kept answer was keyed by.
        Assert.Matches("^[0-9a-f]{8}:1$", reset.Generation);
    }

    [Fact]
    public async Task The_stand_ins_state_is_refused_to_a_browsers_session_and_to_a_name_no_provider_has()
    {
        var (cookie, antiforgery) = await Session();
        var browsed = Request(HttpMethod.Get, "/standins/acme", bearer: false, cookie: cookie, host: Browser);
        var changed = Request(HttpMethod.Post, "/standins/acme/reset", bearer: false, cookie: cookie, host: Browser, origin: _collector.BrowserOrigin, body: """{"v":1,"person":null}""");
        changed.Headers.Add(DevCollector.Antiforgery, antiforgery);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(browsed)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(changed)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Request(HttpMethod.Get, $"/standins/{new string('a', DevShapes.StandInName + 1)}"))).StatusCode);
    }

    [Fact]
    public async Task A_Hosts_records_are_taken_from_its_own_credential_with_no_origin_and_none_from_another_site()
    {
        var credential = HostCredential();

        Assert.Equal(HttpStatusCode.Accepted, (await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: $"[{Fixture("trace.v1.json")}]", token: credential))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Send(Request(HttpMethod.Post, DevShapes.SendsIngest, body: "[]", token: credential))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: "[]", token: credential, origin: "http://evil.localhost:1"))).StatusCode);
        Assert.Single(_collector.Traces.Newest(10, _ => true));
    }

    [Theory]
    [InlineData("a web")]
    [InlineData("a Host outside Development")]
    [InlineData("a launch whose dev ended")]
    [InlineData("a launch that left")]
    [InlineData("another run")]
    public async Task A_credential_dev_hands_no_live_Host_of_this_run_is_refused(string whose)
    {
        var credential = whose switch
        {
            "a web" => HostCredential(web: true),
            "a Host outside Development" => HostCredential(development: false),
            "a launch whose dev ended" => HostCredential(process: new DevProcess(Environment.ProcessId, DevProcess.Current.StartedAt.AddHours(-1))),
            "a launch that left" => HostCredential(),
            _ => DevCollector.HostCredential(DevCollector.NewToken(), "one", "/app/Api/Api.csproj"),
        };
        if (whose == "a launch that left")
        {
            _collector.Run.Remove("one");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: "[]", token: credential))).StatusCode);
    }

    [Fact]
    public void Each_Host_of_each_launch_has_its_own_and_a_restarted_one_the_same()
    {
        var token = DevCollector.NewToken();

        Assert.Equal(DevCollector.HostCredential(token, "one", "/app/Api/Api.csproj"), DevCollector.HostCredential(token, "one", "/app/Api/Api.csproj"));
        Assert.Equal(4, new[]
        {
            DevCollector.HostCredential(token, "one", "/app/Api/Api.csproj"), DevCollector.HostCredential(token, "one", "/app/Worker/Worker.csproj"),
            DevCollector.HostCredential(token, "two", "/app/Api/Api.csproj"), token,
        }.Distinct().Count());
    }

    [Fact]
    public async Task A_launch_of_a_tool_that_hands_its_Hosts_the_runs_token_joins_nothing()
    {
        var earlier = new DevLaunch("earlier", DevProcess.Current, [new DevRunnable("Api", "/app/Api.csproj", false, true, false, true, "http://localhost:5101")]);

        var refused = await Send(Request(HttpMethod.Post, "/run/launches", body: JsonSerializer.Serialize(earlier, DevJson.Wire)));

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Fix: stop the running dotnet levee dev", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(_collector.Run.Launches());
    }

    [Theory]
    [InlineData("attacker.example:80")]
    [InlineData("localhost")]
    [InlineData("other.collector.localhost")]
    public async Task A_request_to_any_other_name_is_refused_before_its_token_is_read(string host)
    {
        Assert.Equal(HttpStatusCode.MisdirectedRequest, (await Send(Request(HttpMethod.Get, "/health", host: host))).StatusCode);
    }

    [Fact]
    public async Task A_hosts_records_are_kept_newest_first_and_read_back()
    {
        var ingested = await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: $"[{Fixture("trace.v1.json")}]"));

        Assert.Equal(HttpStatusCode.Accepted, ingested.StatusCode);
        var traces = JsonNode.Parse(await (await Send(Request(HttpMethod.Get, "/traces"))).Content.ReadAsStringAsync(Ct))!.AsArray();
        Assert.Equal("0192f0c4a1b27c3d8e9f0a1b2c3d4e5f", Assert.Single(traces)!["callId"]!.GetValue<string>());
        var one = JsonNode.Parse(await (await Send(Request(HttpMethod.Get, "/traces/0192f0c4a1b27c3d8e9f0a1b2c3d4e5f"))).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("passedThrough", one["steps"]![1]!["call"]!["disposition"]!.GetValue<string>());
        Assert.Null(one["traceId"]);
        // A Host before 0.17.1 names no role nor replay: served without either.
        Assert.False(one["sql"]![0]!.AsObject().ContainsKey("role"));
        Assert.False(one["steps"]![1]!["call"]!.AsObject().ContainsKey("replayed"));
    }

    [Fact]
    public async Task A_statements_role_and_a_replayed_provider_call_are_kept_and_served()
    {
        var later = JsonNode.Parse(Fixture("trace.v1.json"))!.AsObject();
        later["sql"]![0]!["role"] = "notes_app";
        later["steps"]![1]!["call"]!["disposition"] = "captured";
        later["steps"]![1]!["call"]!["replayed"] = true;

        var ingested = JsonNode.Parse(await (await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: $"[{later.ToJsonString()}]"))).Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(1, ingested["kept"]!.GetValue<int>());
        var one = JsonNode.Parse(await (await Send(Request(HttpMethod.Get, "/traces/0192f0c4a1b27c3d8e9f0a1b2c3d4e5f"))).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("notes_app", one["sql"]![0]!["role"]!.GetValue<string>());
        Assert.Equal(("captured", true), (one["steps"]![1]!["call"]!["disposition"]!.GetValue<string>(), one["steps"]![1]!["call"]!["replayed"]!.GetValue<bool>()));
    }

    [Fact]
    public void The_fixtures_read_as_the_host_wrote_them()
    {
        var trace = DevCollectorRoutes.Read<DevTrace>(JsonDocument.Parse(Fixture("trace.v1.json")).RootElement, DevShapes.TraceBytes)!;
        var send = DevCollectorRoutes.Read<DevSend>(JsonDocument.Parse(Fixture("send.v1.json")).RootElement, DevShapes.SendBytes)!;

        Assert.Equal(DevCallKind.Job, trace.Kind);
        Assert.Null(trace.TraceId);
        Assert.Equal("0192f0c4a0007c3d8e9f0a1b2c3d4e5f", trace.LinkedCallId);
        Assert.Equal(new DevProviderCall("Zips", "lookup", DevDisposition.PassedThrough, 200), trace.Steps[1].Call);
        Assert.Null(trace.Sql[0].Role);
        Assert.True(DevCollectorRoutes.Valid(trace));
        Assert.True(send.CodeBearing);
        Assert.Equal(["ada@example.com"], send.To);
        Assert.True(DevCollectorRoutes.Valid(send));
    }

    [Theory]
    [InlineData("v", null)]
    [InlineData("v", "2")]
    [InlineData("callId", null)]
    [InlineData("callId", "null")]
    [InlineData("codeBearing", null)]
    [InlineData("to", "null")]
    public async Task A_send_missing_a_member_or_of_another_version_is_dropped_and_the_rest_kept(string member, string? value)
    {
        var broken = JsonNode.Parse(Fixture("send.v1.json"))!.AsObject();
        broken.Remove(member);
        if (value is not null)
        {
            broken[member] = JsonNode.Parse(value);
        }
        var kept = JsonNode.Parse(Fixture("send.v1.json"))!.AsObject();
        kept["id"] = "0192f0c4a1b37c3d8e9f0a1b2c3d4e60";

        var answer = JsonNode.Parse(await (await Send(Request(HttpMethod.Post, DevShapes.SendsIngest, body: $"[{broken.ToJsonString()},{kept.ToJsonString()}]"))).Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(1, answer["kept"]!.GetValue<int>());
        Assert.Equal(1, answer["dropped"]!.GetValue<int>());
        Assert.Equal("0192f0c4a1b37c3d8e9f0a1b2c3d4e60", Assert.Single(_collector.Sends.Newest(10)).Id);
    }

    [Fact]
    public async Task A_record_past_its_cap_or_a_provider_step_without_its_call_is_dropped()
    {
        var big = JsonNode.Parse(Fixture("send.v1.json"))!.AsObject();
        big["text"] = new string('x', DevShapes.SendBytes);
        var stepless = JsonNode.Parse(Fixture("trace.v1.json"))!.AsObject();
        stepless["steps"]![1]!["call"] = null;

        await Send(Request(HttpMethod.Post, DevShapes.SendsIngest, body: $"[{big.ToJsonString()}]"));
        await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: $"[{stepless.ToJsonString()}]"));

        Assert.Empty(_collector.Sends.Newest(10));
        Assert.Empty(_collector.Traces.Newest(10));
    }

    [Fact]
    public async Task The_ring_keeps_the_newest_it_holds()
    {
        for (var i = 0; i < 5; i++)
        {
            var trace = JsonNode.Parse(Fixture("trace.v1.json"))!.AsObject();
            trace["callId"] = $"call-{i}";
            await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, body: $"[{trace.ToJsonString()}]"));
        }

        Assert.Equal(["call-4", "call-3", "call-2"], _collector.Traces.Newest(10).Select(t => t.CallId));
    }

    [Fact]
    public async Task A_code_is_served_only_through_its_lookup_by_recipient()
    {
        await Send(Request(HttpMethod.Post, DevShapes.SendsIngest, body: $"[{Fixture("send.v1.json")}]"));

        foreach (var path in new[] { "/sends", "/sends/0192f0c4a1b37c3d8e9f0a1b2c3d4e5f" })
        {
            var listed = await (await Send(Request(HttpMethod.Get, path))).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("123456", listed, StringComparison.Ordinal);
            Assert.DoesNotContain("\"subject\"", listed, StringComparison.Ordinal);
            Assert.DoesNotContain("\"text\"", listed, StringComparison.Ordinal);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Request(HttpMethod.Get, "/codes"))).StatusCode);
        Assert.Equal("[]", await (await Send(Request(HttpMethod.Get, "/codes?to=bob@example.com"))).Content.ReadAsStringAsync(Ct));
        Assert.Contains("123456", await (await Send(Request(HttpMethod.Get, "/codes?to=ADA@example.com"))).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Codes_are_served_newest_sent_first_whenever_each_arrived()
    {
        var sent = DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (id, at) in new[] { ("newer", sent.AddSeconds(30)), ("older", sent) })
        {
            var send = JsonNode.Parse(Fixture("send.v1.json"))!.AsObject();
            send["id"] = id;
            send["at"] = at;
            await Send(Request(HttpMethod.Post, DevShapes.SendsIngest, body: $"[{send.ToJsonString()}]"));
        }

        var codes = JsonNode.Parse(await (await Send(Request(HttpMethod.Get, "/codes?to=ada@example.com"))).Content.ReadAsStringAsync(Ct))!.AsArray();

        Assert.Equal(["newer", "older"], codes.Select(c => c!["id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_model_is_a_running_Hosts()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Get, "/model"))).StatusCode);
    }

    [Fact]
    public async Task The_model_of_several_Hosts_names_each_to_choose_from()
    {
        _collector.Run.Add(new DevLaunch("two", DevProcess.Current, [
            new DevRunnable("Api", Path.Combine(_root, "Api", "Api.csproj"), false, true, false, true, "http://localhost:5101"),
            new DevRunnable("Worker", Path.Combine(_root, "Worker", "Worker.csproj"), false, false, false, true, null),
            new DevRunnable("Site", Path.Combine(_root, "Site", "Site.csproj"), true, true, false, true, "http://localhost:5173")]));

        var several = await Send(Request(HttpMethod.Get, "/model"));
        var unknown = await Send(Request(HttpMethod.Get, "/model?host=Site"));

        Assert.Equal(HttpStatusCode.BadRequest, several.StatusCode);
        var message = await several.Content.ReadAsStringAsync(Ct);
        Assert.Contains("?host=Api", message, StringComparison.Ordinal);
        Assert.Contains("?host=Worker", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Site", message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("?host=Api", await unknown.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_is_chosen_by_the_assembly_its_build_names()
    {
        _collector.Run.Add(new DevLaunch("two", DevProcess.Current, [
            new DevRunnable("Api", Path.Combine(_root, "Api", "Api.csproj"), false, true, false, true, "http://localhost:5101", Assembly: "Billing.Service"),
            new DevRunnable("Worker", Path.Combine(_root, "Worker", "Worker.csproj"), false, false, false, true, null, Assembly: "Worker")]));

        var several = await Send(Request(HttpMethod.Get, "/model"));
        // Chosen, then read from a build this test has none of: past the choosing, so not a Host it can't find.
        var chosen = await Send(Request(HttpMethod.Get, "/model?host=Billing.Service"));

        var message = await several.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Api, built as Billing.Service", message, StringComparison.Ordinal);
        Assert.Contains("?host=Billing.Service", message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, chosen.StatusCode);
    }

    [Fact]
    public async Task An_assembly_name_chooses_its_Host_over_another_Hosts_project_of_that_name()
    {
        // Api.csproj builds Worker; Worker.csproj builds Jobs.
        _collector.Run.Add(new DevLaunch("two", DevProcess.Current, [
            new DevRunnable("Api", Path.Combine(_root, "Api", "Api.csproj"), false, true, false, true, "http://localhost:5101", Assembly: "Worker"),
            new DevRunnable("Worker", Path.Combine(_root, "Worker", "Worker.csproj"), false, false, false, true, null, Assembly: "Jobs")]));

        var several = await (await Send(Request(HttpMethod.Get, "/model"))).Content.ReadAsStringAsync(Ct);
        var chosen = await Send(Request(HttpMethod.Get, "/model?host=Worker"));

        // Chosen alone, then read from a build this test has none of.
        Assert.Equal(HttpStatusCode.Conflict, chosen.StatusCode);
        Assert.Contains("Fix: ?host=Worker, ?host=Jobs.", several, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/model?format=svg")]
    [InlineData("/model?view=roles")]
    [InlineData("/model?format=c4&view=roles")]
    [InlineData("/model?format=mermaid&view=everything")]
    public async Task A_model_asked_for_in_a_shape_it_has_none_of_is_refused_saying_which(string path)
    {
        var answer = await Send(Request(HttpMethod.Get, path));

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("Fix: ?", await answer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_answer_is_kept_by_no_cache_and_sent_nowhere_as_a_referrer()
    {
        var answer = await Send(Request(HttpMethod.Post, "/launch"));

        Assert.True(answer.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", Assert.Single(answer.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task A_launch_url_opens_one_session_once_on_the_browsers_own_origin()
    {
        var url = new Uri(JsonNode.Parse(await (await Send(Request(HttpMethod.Post, "/launch"))).Content.ReadAsStringAsync(Ct))!["url"]!.GetValue<string>());
        Assert.Equal(_collector.BrowserHost, url.Host);

        // Not on the CLI's address: the cookie would be that host's.
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Get, url.AbsolutePath, bearer: false))).StatusCode);
        var redeemed = await Send(Request(HttpMethod.Get, url.AbsolutePath, bearer: false, host: Browser));
        Assert.Equal(HttpStatusCode.Redirect, redeemed.StatusCode);
        var cookie = Assert.Single(redeemed.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Get, url.AbsolutePath, bearer: false, host: Browser))).StatusCode);
    }

    [Fact]
    public void Two_checkouts_collectors_are_two_origins()
    {
        var other = Directory.CreateTempSubdirectory("levee-collector-").FullName;
        try
        {
            Assert.NotEqual(DevCollector.BrowserHostOf(_root), DevCollector.BrowserHostOf(other));
            Assert.EndsWith(".collector.localhost", DevCollector.BrowserHostOf(other), StringComparison.Ordinal);
            // One label under localhost is a web's (--named-origins): never a collector's.
            Assert.Equal(3, DevCollector.BrowserHostOf(other).Split('.').Length);
        }
        finally
        {
            Directory.Delete(other);
        }
    }

    [Fact]
    public async Task A_browsers_session_reads_but_never_ingests_nor_mints_a_launch()
    {
        var (cookie, _) = await Session();

        Assert.Equal(HttpStatusCode.OK, (await Send(Request(HttpMethod.Get, "/traces", bearer: false, cookie: cookie, host: Browser))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Request(HttpMethod.Post, DevShapes.TracesIngest, bearer: false, cookie: cookie, host: Browser,
            origin: _collector.BrowserOrigin, body: "[]"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Request(HttpMethod.Post, "/launch", bearer: false, cookie: cookie, host: Browser, origin: _collector.BrowserOrigin))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Request(HttpMethod.Get, "/session"))).StatusCode);
    }

    [Fact]
    public async Task A_change_a_feature_maps_later_is_held_to_the_browsers_origin_and_antiforgery_without_asking()
    {
        var (cookie, antiforgery) = await Session();
        Task<HttpResponseMessage> Change(string? origin, string? token, bool bearer = false)
        {
            var request = Request(HttpMethod.Post, "/feature/change", bearer: bearer, cookie: bearer ? null : cookie, origin: origin, host: bearer ? null : Browser);
            if (token is not null)
            {
                request.Headers.Add(DevCollector.Antiforgery, token);
            }
            return Send(request);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: null, token: antiforgery)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: "http://evil.localhost:1", token: antiforgery)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: $"http://{_collector.BrowserHost}:1", token: antiforgery)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: _collector.BrowserOrigin, token: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: _collector.BrowserOrigin, token: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(origin: _collector.BrowserOrigin, token: antiforgery)).StatusCode);
        // The CLI sends no origin; a bearer with another site's is refused all the same.
        Assert.Equal(HttpStatusCode.OK, (await Change(origin: null, token: null, bearer: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(origin: "http://evil.localhost:1", token: null, bearer: true)).StatusCode);
    }

    [Fact]
    public async Task A_launch_joins_the_run_and_leaves_it_and_one_whose_process_ended_is_dropped()
    {
        var launch = new DevLaunch("joined", DevProcess.Current, [new DevRunnable("Site", "/app/Site.csproj", true, true, false, true, "http://localhost:5101")], OwnCredentials: true);
        var dead = new DevLaunch("dead", new DevProcess(Environment.ProcessId, DevProcess.Current.StartedAt.AddHours(-1)), []);
        _collector.Run.Add(dead);

        Assert.Equal(HttpStatusCode.OK, (await Send(Request(HttpMethod.Post, "/run/launches", body: JsonSerializer.Serialize(launch, DevJson.Served)))).StatusCode);
        Assert.Equal(["joined"], _collector.Run.Launches().Select(l => l.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(Request(HttpMethod.Delete, "/run/launches/joined"))).StatusCode);
        Assert.Empty(_collector.Run.Launches());
    }
}

/// <summary>The collector's one listener, whatever the shell's environment names beside it.</summary>
[Collection(nameof(ProcessEnvironmentAlone))]
public sealed class DevCollectorListenerTests
{
    [Fact]
    public async Task It_listens_on_127_0_0_1_alone_whatever_the_environment_names()
    {
        string[] names = ["ASPNETCORE_URLS", "Kestrel__Endpoints__Extra__Url"];
        var before = names.Select(Environment.GetEnvironmentVariable).ToList();
        var root = Directory.CreateTempSubdirectory("levee-collector-").FullName;
        foreach (var name in names)
        {
            Environment.SetEnvironmentVariable(name, "http://0.0.0.0:0");
        }
        try
        {
            await using var collector = await DevCollector.StartAsync(root, new DevRun(root), TestContext.Current.CancellationToken);

            Assert.Equal([$"http://127.0.0.1:{collector.Port}"], collector.Addresses);
            Assert.True(DevShapes.Loopback(collector.Url.ToString()));
        }
        finally
        {
            for (var i = 0; i < names.Length; i++)
            {
                Environment.SetEnvironmentVariable(names[i], before[i]);
            }
            Directory.Delete(root, recursive: true);
        }
    }
}
