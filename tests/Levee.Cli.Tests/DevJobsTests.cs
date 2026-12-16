using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Oxbow;

namespace Levee.Cli.Tests;

/// <summary>
/// The queue through the checkout's collector: Oxbow's states as a person debugging the Worker asks after them, stuck jobs
/// found however many run, one job's attempts with nothing a handler wrote, a retry as Oxbow answers it (a stuck job's, a
/// rescue asked for the attempt read), behind the run's token and a browser's origin and antiforgery; and dotnet levee
/// dev jobs reading it.
/// </summary>
public sealed class DevJobsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-jobs-").FullName;
    private readonly FakeQueue _queue = new();
    private DevCollector _collector = null!;
    private HttpClient _http = null!;
    private string _root = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), "<Solution />");
        _root = DevDatabase.Root(_dir);
        _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct, queue: _queue);
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = _collector.Url };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _collector.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private HttpRequestMessage Request(HttpMethod method, string path, bool bearer = true, string? cookie = null, string? origin = null, string? host = null)
    {
        var request = new HttpRequestMessage(method, path.TrimStart('/'));
        if (bearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);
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
        return request;
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        using (request)
        {
            return await _http.SendAsync(request, Ct);
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> Get(string path)
    {
        var response = await Send(Request(HttpMethod.Get, path));
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<JsonArray> Jobs(string query = "")
    {
        var (status, body) = await Get($"/jobs{query}");
        Assert.Equal(HttpStatusCode.OK, status);
        return JsonNode.Parse(body)!["jobs"]!.AsArray();
    }

    internal static JobRow Row(long id, JobState state, string kind = "levee_operation", string args = """{"operation":"CreateNote"}""", string metadata = "{}",
        DateTimeOffset? attempted = null, IReadOnlyList<AttemptError>? errors = null, int attempt = 1) => new()
        {
            Id = id,
            State = state,
            Attempt = attempt,
            MaxAttempts = 3,
            AttemptedAt = attempted ?? (state == JobState.Running ? Now.AddSeconds(-5) : null),
            AttemptedBy = [],
            CreatedAt = Now.AddMinutes(-30),
            FinalizedAt = state is JobState.Completed or JobState.Cancelled or JobState.Discarded ? Now.AddMinutes(-1) : null,
            ScheduledAt = Now.AddMinutes(-20),
            Priority = 1,
            Args = JsonDocument.Parse(args).RootElement.Clone(),
            Errors = errors ?? [],
            Kind = kind,
            Metadata = JsonDocument.Parse(metadata).RootElement.Clone(),
            Queue = "default",
            Tags = [],
        };

    public static TheoryData<string, string> Routes => new() { { "GET", "/jobs" }, { "GET", "/jobs/1" }, { "POST", "/jobs/1/retry" } };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Every_jobs_route_refuses_a_request_without_the_runs_token(string method, string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Request(new HttpMethod(method), path, bearer: false))).StatusCode);
        Assert.Equal(0, _queue.Client.Retries);
    }

    [Fact]
    public async Task Oxbows_eight_states_are_served_as_the_six_a_person_asks_after_newest_first()
    {
        _queue.Client.Rows.AddRange([Row(1, JobState.Available), Row(2, JobState.Scheduled), Row(3, JobState.Pending), Row(4, JobState.Running),
            Row(5, JobState.Retryable), Row(6, JobState.Discarded), Row(7, JobState.Completed), Row(8, JobState.Cancelled)]);

        var jobs = await Jobs();

        Assert.Equal(new long[] { 8, 7, 6, 5, 4, 3, 2, 1 }, jobs.Select(j => j!["id"]!.GetValue<long>()));
        Assert.Equal(["cancelled", "completed", "dead", "failed", "running", "pending", "pending", "pending"], jobs.Select(j => j!["state"]!.GetValue<string>()));
        Assert.All(jobs, j => Assert.Equal(1, j!["v"]!.GetValue<int>()));
    }

    [Fact]
    public async Task A_state_asked_for_is_the_one_oxbow_filters_by()
    {
        _queue.Client.Rows.AddRange([Row(1, JobState.Available), Row(2, JobState.Retryable), Row(3, JobState.Discarded), Row(4, JobState.Completed)]);

        Assert.Equal(new long[] { 3, 2 }, (await Jobs("?state=failed,dead")).Select(j => j!["id"]!.GetValue<long>()));
        Assert.Equal([JobState.Discarded, JobState.Retryable], _queue.Client.Asked[^1].States!.Order());
    }

    [Fact]
    public async Task An_unknown_state_is_refused_naming_those_there_are()
    {
        var (status, body) = await Get("/jobs?state=broken");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("pending, running, stuck, failed, dead, completed, cancelled", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_running_job_quiet_past_two_minutes_is_stuck_and_one_seen_lately_by_its_attempt_or_a_heartbeat_isnt()
    {
        _queue.Client.Rows.AddRange([
            Row(1, JobState.Running, attempted: Now.AddMinutes(-10)),
            Row(2, JobState.Running, attempted: Now.AddSeconds(-10)),
            // A heartbeat outlives its attempt: the later of the two is when the run was last seen.
            Row(3, JobState.Running, attempted: Now.AddMinutes(-10), metadata: $$"""{"oxbow:heartbeat_at":"{{Now.AddSeconds(-10):O}}"}"""),
            Row(4, JobState.Running, attempted: Now.AddSeconds(-10), metadata: $$"""{"oxbow:heartbeat_at":"{{Now.AddMinutes(-10):O}}"}"""),
        ]);

        Assert.Equal(new long[] { 1 }, (await Jobs("?state=stuck")).Select(j => j!["id"]!.GetValue<long>()));
        var running = await Jobs("?state=running");
        Assert.Equal(new long[] { 4, 3, 2, 1 }, running.Select(j => j!["id"]!.GetValue<long>()));
        Assert.Equal([false, false, false, true], running.Select(j => j!["stuck"]!.GetValue<bool>()));
        Assert.All(running, j => Assert.Equal("running", j!["state"]!.GetValue<string>()));
        Assert.Equal(120, JsonNode.Parse((await Get("/jobs?state=stuck")).Body)!["stuckAfterSeconds"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_stuck_job_behind_a_pages_worth_of_live_ones_is_still_found()
    {
        _queue.Client.Rows.Add(Row(1, JobState.Running, attempted: Now.AddMinutes(-10)));
        _queue.Client.Rows.AddRange(Enumerable.Range(2, DevJobs.StuckPage + 100).Select(i => Row(i, JobState.Running)));

        var list = JsonNode.Parse((await Get("/jobs?state=stuck")).Body)!;

        Assert.Equal(new long[] { 1 }, list["jobs"]!.AsArray().Select(j => j!["id"]!.GetValue<long>()));
        Assert.False(list["truncated"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_scan_for_stuck_jobs_says_when_it_stopped_before_reading_every_running_one()
    {
        _queue.Client.Rows.Add(Row(1, JobState.Running, attempted: Now.AddMinutes(-10)));
        _queue.Client.Rows.AddRange(Enumerable.Range(2, DevJobs.StuckScan + 10).Select(i => Row(i, JobState.Running)));

        var list = JsonNode.Parse((await Get("/jobs?state=stuck")).Body)!;

        Assert.Empty(list["jobs"]!.AsArray());
        Assert.True(list["truncated"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Failed_and_stuck_together_are_merged_newest_first_and_cut_after()
    {
        _queue.Client.Rows.AddRange([Row(1, JobState.Retryable), Row(2, JobState.Running, attempted: Now.AddMinutes(-10)), Row(3, JobState.Retryable),
            Row(4, JobState.Running)]);

        Assert.Equal(new long[] { 3, 2 }, (await Jobs("?state=failed,stuck&last=2")).Select(j => j!["id"]!.GetValue<long>()));
    }

    [Fact]
    public async Task One_jobs_attempts_show_how_each_ended_and_levees_own_code_and_nothing_a_handler_or_a_process_wrote()
    {
        var call = new string('a', 32);
        var trace = new string('b', 32);
        _queue.Client.Rows.Add(Row(7, JobState.Discarded, attempt: 6,
            args: """{"operation":"CreateNote","input":{"token":"sk_live_input"}}""",
            metadata: $$"""{"levee:call":"{{call}}","levee:by":{"subject":"secret_subject"},"note":"secret_meta"}""",
            errors:
            [
                new(Now.AddMinutes(-6), 1, $"OperationUnavailableException: internal (trace {trace})", "   at Secret.Method() in /src/Secret.cs"),
                new(Now.AddMinutes(-5), 2, "JobRetryException: sk_live_abc123", "   at Secret.Process()"),
                new(Now.AddMinutes(-4), 3, "JobCancelException: customer.secret123", null),
                new(Now.AddMinutes(-3), 4, "InvalidOperationException: password=hunter2", "   at Secret.Handler()"),
                new(Now.AddMinutes(-2), 5, "Stuck job rescued by Oxbow's rescuer.", null),
                new(Now.AddMinutes(-1), 6, "TimeoutException: Job timed out after 00:01:00.", null),
            ]));

        var (status, body) = await Get("/jobs/7");

        Assert.Equal(HttpStatusCode.OK, status);
        var job = JsonNode.Parse(body)!;
        Assert.Equal(call, job["linkedCallId"]!.GetValue<string>());
        Assert.Equal("CreateNote", job["operation"]!.GetValue<string>());
        var attempts = job["attempts"]!.AsArray();
        Assert.Equal(["threw", "threw", "threw", "threw", "rescued", "timedOut"], attempts.Select(a => a!["end"]!.GetValue<string>()));
        Assert.Equal("internal", attempts[0]!["code"]!.GetValue<string>());
        Assert.Equal(trace, attempts[0]!["trace"]!.GetValue<string>());
        Assert.Equal(["OperationUnavailableException", "JobRetryException", "JobCancelException", "InvalidOperationException"],
            attempts.Take(4).Select(a => a!["exception"]!.GetValue<string>()));
        Assert.All(attempts.Skip(1), a => Assert.Null(a!["code"]));
        foreach (var secret in new[] { "sk_live", "customer.secret123", "hunter2", "Secret.", "secret_meta", "secret_subject", "input", "args", "metadata" })
        {
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("levee_operation_sealed", """{"operation":"CreateNote"}""", null, null)]
    [InlineData("levee_operation", """{"operation":"CreateNote","Operation":"Other"}""", null, null)]
    [InlineData("levee_operation", """{"operation":"sk live with spaces"}""", null, null)]
    [InlineData("levee_operation", """{"operation":7}""", null, null)]
    [InlineData("levee_process", """{"process":"Acme.Jobs.Refresh, Acme.Application"}""", null, "Acme.Jobs.Refresh")]
    [InlineData("levee_process_sealed", """{"process":"Acme.Jobs.Refresh, Acme.Application"}""", null, null)]
    [InlineData("an_apps_own", """{"operation":"CreateNote"}""", null, null)]
    public async Task What_a_job_runs_is_named_only_from_an_unsealed_job_of_levees_in_the_shape_levee_writes_it(string kind, string args, string? operation, string? process)
    {
        _queue.Client.Rows.Add(Row(1, JobState.Available, kind: kind, args: args));

        var job = JsonNode.Parse((await Get("/jobs/1")).Body)!;

        Assert.Equal(operation, job["operation"]?.GetValue<string>());
        Assert.Equal(process, job["process"]?.GetValue<string>());
        Assert.Equal(kind, job["kind"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"levee:call":"not-a-call"}""")]
    [InlineData("""{"levee:call":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}""")]
    [InlineData("""{"levee:call":7}""")]
    [InlineData("[]")]
    public async Task A_link_to_the_enqueuer_is_only_a_call_id_as_dev_trace_writes_one(string metadata)
    {
        _queue.Client.Rows.Add(Row(1, JobState.Available, metadata: metadata));

        var body = (await Get("/jobs/1")).Body;

        Assert.Null(JsonNode.Parse(body)!["linkedCallId"]);
        Assert.DoesNotContain("not-a-call", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_that_isnt_there_is_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/jobs/404")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Post, "/jobs/404/retry"))).StatusCode);
    }

    [Fact]
    public async Task A_dead_job_is_retried_and_answered_as_oxbow_left_it()
    {
        _queue.Client.Rows.Add(Row(6, JobState.Discarded));

        var response = await Send(Request(HttpMethod.Post, "/jobs/6/retry"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("pending", JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["state"]!.GetValue<string>());
        Assert.Equal(1, _queue.Client.Retries);
    }

    [Fact]
    public async Task A_retry_of_a_stuck_job_asks_oxbows_rescuer_for_the_attempt_seen_and_is_accepted()
    {
        var attempted = Now.AddMinutes(-10);
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: attempted));

        var response = await Send(Request(HttpMethod.Post, $"/jobs/4/retry?attemptedAt={Uri.EscapeDataString(attempted.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("running", job["state"]!.GetValue<string>());
        Assert.NotNull(job["rescueRequestedAt"]);
        Assert.Equal([(4L, attempted, DevJobs.StuckAfter)], _queue.Client.Rescues);
    }

    [Fact]
    public async Task A_retry_of_a_stuck_job_without_the_attempt_seen_asks_for_the_one_running()
    {
        var attempted = Now.AddMinutes(-10);
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: attempted));

        Assert.Equal(HttpStatusCode.Accepted, (await Send(Request(HttpMethod.Post, "/jobs/4/retry"))).StatusCode);
        Assert.Equal(attempted, _queue.Client.Rescues.Single().AttemptedAt);
    }

    [Fact]
    public async Task A_retry_of_a_job_heard_from_lately_requests_no_rescue_and_says_it_isnt_stuck()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddSeconds(-30)));

        var response = await Send(Request(HttpMethod.Post, "/jobs/4/retry"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var refusal = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains("isn't stuck and no rescue was requested", refusal.RootElement.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Null(_queue.Client.Rows.Single().RescueRequestedAt);
    }

    [Fact]
    public async Task A_retry_asked_for_an_attempt_thats_no_longer_running_requests_no_rescue_and_says_a_new_one_started()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddMinutes(-10), attempt: 2));
        var earlier = Uri.EscapeDataString(Now.AddMinutes(-30).ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        var response = await Send(Request(HttpMethod.Post, $"/jobs/4/retry?attemptedAt={earlier}"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("started a new attempt", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(_queue.Client.Rows.Single().RescueRequestedAt);
    }

    [Fact]
    public async Task A_rescue_asked_for_an_attempt_that_finished_before_it_came_runs_nothing_again_and_says_so()
    {
        var attempted = Now.AddMinutes(-10);
        _queue.Client.Rows.Add(Row(4, JobState.Completed, attempted: attempted));

        var response = await Send(Request(HttpMethod.Post, $"/jobs/4/retry?attemptedAt={Uri.EscapeDataString(attempted.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("is completed now", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, _queue.Client.Retries);
        Assert.Equal(JobState.Completed, _queue.Client.Rows.Single().State);
    }

    [Fact]
    public async Task A_stuck_job_gone_before_its_rescue_is_asked_for_is_not_found()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddMinutes(-10)));
        _queue.Client.Rescued = _ => null;

        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Post, "/jobs/4/retry"))).StatusCode);
    }

    [Fact]
    public async Task A_rescue_answered_with_the_job_moved_on_is_refused_naming_where_it_went()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddMinutes(-10)));
        _queue.Client.Rescued = _ => Row(4, JobState.Completed);

        var response = await Send(Request(HttpMethod.Post, "/jobs/4/retry"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("is completed now", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attempt_asked_after_that_isnt_a_time_is_refused_saying_what_it_takes()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddMinutes(-10)));

        var response = await Send(Request(HttpMethod.Post, "/jobs/4/retry?attemptedAt=yesterday"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("as GET /jobs/{id} serves it", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(_queue.Client.Rescues);
    }

    [Fact]
    public async Task A_job_that_starts_or_goes_between_a_read_and_its_retry_is_answered_as_oxbow_found_it()
    {
        _queue.Client.Rows.Add(Row(5, JobState.Retryable));

        _queue.Client.Retried = _ => Row(5, JobState.Running);
        _queue.Client.Rescued = _ => Row(5, JobState.Running);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Request(HttpMethod.Post, "/jobs/5/retry"))).StatusCode);
        _queue.Client.Retried = _ => null;
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Request(HttpMethod.Post, "/jobs/5/retry"))).StatusCode);
    }

    [Fact]
    public async Task A_retry_whose_unique_key_a_live_job_holds_is_refused_without_what_postgres_said()
    {
        _queue.Client.Rows.Add(Row(5, JobState.Discarded));
        _queue.Client.Retried = _ => throw new PostgresException("duplicate key value violates unique constraint: secret_detail", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);

        var response = await Send(Request(HttpMethod.Post, "/jobs/5/retry"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("unique key", body, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_detail", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_retry_from_a_browser_needs_the_collectors_origin_and_its_antiforgery_and_the_cli_sends_neither()
    {
        _queue.Client.Rows.Add(Row(6, JobState.Discarded));
        var browser = $"{_collector.BrowserHost}:{_collector.Port}";
        var url = new Uri(JsonNode.Parse(await (await Send(Request(HttpMethod.Post, "/launch"))).Content.ReadAsStringAsync(Ct))!["url"]!.GetValue<string>());
        var redeemed = await Send(Request(HttpMethod.Get, url.AbsolutePath, bearer: false, host: browser));
        var cookie = Assert.Single(redeemed.Headers.GetValues("Set-Cookie")).Split(';')[0].Split('=', 2)[1];
        var antiforgery = JsonNode.Parse(await (await Send(Request(HttpMethod.Get, "/session", bearer: false, cookie: cookie, host: browser))).Content
            .ReadAsStringAsync(Ct))!["antiforgery"]!.GetValue<string>();
        Task<HttpResponseMessage> Retry(string? origin, string? token)
        {
            var request = Request(HttpMethod.Post, "/jobs/6/retry", bearer: false, cookie: cookie, origin: origin, host: browser);
            if (token is not null)
            {
                request.Headers.Add(DevCollector.Antiforgery, token);
            }
            return Send(request);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await Retry("http://evil.localhost:1", antiforgery)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Retry(_collector.BrowserOrigin, null)).StatusCode);
        Assert.Equal(0, _queue.Client.Retries);
        Assert.Equal(HttpStatusCode.OK, (await Retry(_collector.BrowserOrigin, antiforgery)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(Request(HttpMethod.Post, "/jobs/6/retry"))).StatusCode);
        Assert.Equal(2, _queue.Client.Retries);
    }

    [Fact]
    public async Task A_queue_that_cant_be_reached_is_unavailable_and_looked_for_again_next_time()
    {
        _queue.Client.Failing = new NpgsqlException("Failed to connect to 127.0.0.1:5433 as secret_role");

        var (status, body) = await Get("/jobs");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.DoesNotContain("secret_role", body, StringComparison.Ordinal);
        Assert.Equal(1, _queue.Forgotten);
    }

    [Fact]
    public async Task A_run_that_made_no_database_with_jobs_has_no_queue_and_says_how_to_get_one()
    {
        await using var collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = collector.Url };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", collector.Token);

        var response = await http.GetAsync("jobs", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Fix: run dotnet levee dev with the Host that runs jobs", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Launches_that_name_two_jobs_roles_are_refused_rather_than_one_guessed()
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("one", DevProcess.Current, [], JobsRole: "jobs"));
        run.Add(new DevLaunch("two", DevProcess.Current, [], JobsRole: "worker"));
        await using var queues = new DevQueues(_root, run, new NoDocker());

        var refused = await Assert.ThrowsAsync<DevQueueRefused>(() => queues.OpenAsync(Ct));

        Assert.Equal(409, refused.Status);
        Assert.Contains("jobs, worker", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_container_of_the_checkouts_name_that_dev_didnt_make_for_it_is_never_read()
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("one", DevProcess.Current, [], JobsRole: "jobs"));
        // Another checkout's labels on a container of this one's name: the port it's on is never connected to.
        var names = DevDatabase.For(_root);
        await using var queues = new DevQueues(_root, run, new NoDocker(Inspected(names with { Checkout = "/elsewhere" })));

        var refused = await Assert.ThrowsAsync<DevQueueRefused>(() => queues.OpenAsync(Ct));

        Assert.Equal(404, refused.Status);
        Assert.Contains("dev didn't make it for this checkout", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_checkouts_container_stopped_is_unavailable_with_its_fix()
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("one", DevProcess.Current, [], JobsRole: "jobs"));
        await using var queues = new DevQueues(_root, run, new NoDocker(Inspected(DevDatabase.For(_root), running: false)));

        var refused = await Assert.ThrowsAsync<DevQueueRefused>(() => queues.OpenAsync(Ct));

        Assert.Equal(503, refused.Status);
        Assert.Contains("Fix: dotnet levee dev starts it", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_queue_that_cant_be_verified_keeps_nothing_it_opened_for_it()
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("one", DevProcess.Current, [], JobsRole: "jobs"));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelling = false;
        List<NpgsqlDataSource> made = [];
        // The container is the checkout's, but nothing answers at its port: every poll fails verifying, or is cancelled doing it.
        await using var queues = new DevQueues(_root, run, new NoDocker(Inspected(DevDatabase.For(_root))), connection =>
        {
            if (cancelling)
            {
                cancelled.Cancel();
            }
            var source = NpgsqlDataSource.Create(connection);
            made.Add(source);
            return source;
        });

        for (var poll = 0; poll < 3; poll++)
        {
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => queues.OpenAsync(Ct));
            queues.Forget();
        }
        cancelling = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queues.OpenAsync(cancelled.Token));

        Assert.Equal(0, queues.Kept);
        Assert.Equal(4, made.Count);
        foreach (var source in made)
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => source.OpenConnectionAsync(Ct).AsTask());
        }
    }

    [Fact]
    public void The_jobs_roles_are_the_live_launches_and_a_launch_that_ended_names_none()
    {
        var run = new DevRun(_root);
        run.Add(new DevLaunch("web", DevProcess.Current, []));
        run.Add(new DevLaunch("worker", DevProcess.Current, [], JobsRole: "jobs"));
        run.Add(new DevLaunch("dead", new DevProcess(Environment.ProcessId, DevProcess.Current.StartedAt.AddHours(-1)), [], JobsRole: "old"));

        Assert.Equal(["jobs"], run.JobsRoles());
    }

    [Theory]
    [InlineData("OperationUnavailableException: internal", "Threw", "OperationUnavailableException", "internal", null)]
    [InlineData("JobCancelException: input.invalid (trace 0123456789abcdef0123456789abcdef)", "Threw", "JobCancelException", "input.invalid", "0123456789abcdef0123456789abcdef")]
    [InlineData("JobCancelException: note.missing", "Threw", "JobCancelException", null, null)]
    [InlineData("JobRetryException: sk_live_abc123", "Threw", "JobRetryException", null, null)]
    [InlineData("JobRetryException: ghp_abcdef0123456789", "Threw", "JobRetryException", null, null)]
    [InlineData("NullReferenceException: Object reference not set to an instance of an object.", "Threw", "NullReferenceException", null, null)]
    [InlineData("InvalidOperationException: internal", "Threw", "InvalidOperationException", null, null)]
    [InlineData("OperationUnavailableException: internal (trace not-hex)", "Threw", "OperationUnavailableException", null, null)]
    [InlineData("Stuck job rescued by Oxbow's rescuer.", "Rescued", null, null, null)]
    [InlineData("TimeoutException: Job timed out after 00:01:00.", "TimedOut", null, null, null)]
    [InlineData("JobCancelledException: Job was cancelled remotely.", "Cancelled", null, null, null)]
    [InlineData("a secret: with a colon", "Threw", null, null, null)]
    public void An_attempts_error_reads_as_how_it_ended_and_levees_own_code_alone(string error, string end, string? exception, string? code, string? trace) =>
        Assert.Equal(new JobFailures.Failure(Enum.Parse<JobFailures.Ended>(end), exception, code, trace), JobFailures.Read(error));

    [Fact]
    public void What_levee_tells_oxbow_is_read_back_as_its_code_and_trace()
    {
        var trace = new string('c', 32);

        Assert.Equal(LeveeErrors.Internal, JobFailures.Read($"OperationUnavailableException: {JobFailures.Told(LeveeErrors.Internal, trace)}").Code);
        Assert.Equal(trace, JobFailures.Read($"JobCancelException: {JobFailures.Told(LeveeErrors.InvalidInput, trace)}").Trace);
    }

    private async Task<(int Code, string Output, string Error)> Cli(params string[] args)
    {
        DevDiscovery.Publish(_root, new DevCollectorFile(_collector.Url.ToString(), _collector.BrowserOrigin, _collector.Token, DevProcess.Current));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(["dev", "jobs", .. args], output, error, _dir, ct: Ct);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Dev_jobs_lists_whats_unfinished_a_line_each_and_leaves_completed_ones_out()
    {
        _queue.Client.Rows.AddRange([Row(1, JobState.Completed), Row(2, JobState.Discarded), Row(3, JobState.Running, attempted: Now.AddMinutes(-10))]);

        var (code, output, _) = await Cli();

        Assert.Equal(0, code);
        Assert.DoesNotContain(JobState.Completed, _queue.Client.Asked[0].States!);
        var lines = output.Split('\n');
        Assert.Matches(@"^\s+3  stuck\s+CreateNote  attempt 1/3  last seen 10m ago$", lines[0]);
        Assert.Matches(@"^\s+2  dead\s+CreateNote  attempt 1/3  ended 1m ago$", lines[1]);
        Assert.Contains("dotnet levee dev jobs retry <id>", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "--failed" }, "failed,dead")]
    [InlineData(new[] { "--stuck" }, "stuck")]
    [InlineData(new[] { "--failed", "--stuck" }, "failed,dead,stuck")]
    public async Task Dev_jobs_failed_and_stuck_ask_the_collector_for_those(string[] flags, string states)
    {
        Assert.Equal(states, DevJobsCommand.States(flags.Contains("--failed"), flags.Contains("--stuck")));
        _queue.Client.Rows.Add(Row(1, JobState.Retryable));

        var (code, _, _) = await Cli(flags);

        Assert.Equal(0, code);
    }

    [Fact]
    public async Task Dev_jobs_json_prints_the_collectors_own()
    {
        _queue.Client.Rows.Add(Row(2, JobState.Discarded));

        var (code, output, _) = await Cli("--failed", "--json");

        Assert.Equal(0, code);
        Assert.Equal(2, JsonNode.Parse(output)!["jobs"]![0]!["id"]!.GetValue<long>());
    }

    [Fact]
    public async Task Dev_jobs_with_an_id_shows_its_attempts_and_the_call_that_enqueued_it()
    {
        var call = new string('d', 32);
        _queue.Client.Rows.Add(Row(9, JobState.Discarded, metadata: $$"""{"levee:call":"{{call}}"}""",
            errors: [new(Now.AddMinutes(-1), 1, "OperationUnavailableException: internal", null)]));

        var (code, output, _) = await Cli("9");

        Assert.Equal(0, code);
        Assert.Contains($"enqueued by call {call}: dotnet levee dev trace {call}", output, StringComparison.Ordinal);
        Assert.Contains("threw OperationUnavailableException: internal", output, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev jobs retry 9 runs it again.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attempt_levee_ended_as_a_bug_names_what_threw_as_its_own_trace_records_it_never_as_its_error_text_says()
    {
        var (first, shared) = (new string('a', 32), new string('b', 32));
        _queue.Client.Rows.Add(Row(9, JobState.Retryable, errors:
        [
            new(Now.AddMinutes(-3), 1, $"OperationUnavailableException: internal (trace {first})", null),
            // Its record says none, though another attempt of the same trace threw: a shared trace joins nothing.
            new(Now.AddMinutes(-2), 2, $"JobRetryException: internal (trace {shared})", null),
            // No record of it in this queue (another run's database has a job 9 too): the row's word stands, and a process's
            // own exception can say anything, never taken for what threw.
            new(Now.AddMinutes(-1), 3, $"JobRetryException: internal (trace {shared}) thrown System.Secret", null),
            // Two records of it: neither is guessed between.
            new(Now.AddMinutes(-1), 4, "JobRetryException: internal", null),
        ]));
        // Recorded with no listener running: no trace id, still the attempt's own.
        _collector.Traces.Add(Trace(new(FakeQueue.Queue, 9, 1), null, Bug("System.ArgumentOutOfRangeException")));
        _collector.Traces.Add(Trace(new(FakeQueue.Queue, 9, 2), shared, Bug(null)));
        _collector.Traces.Add(Trace(new(FakeQueue.Queue, 8, 2), shared, Bug("System.TimeoutException")));
        _collector.Traces.Add(Trace(null, shared, Bug("System.InvalidOperationException"), DevCallKind.Operation));
        _collector.Traces.Add(Trace(new("127.0.0.1:5432/other", 9, 3), null, Bug("System.FormatException")));
        _collector.Traces.Add(Trace(new(FakeQueue.Queue, 9, 4), null, Bug("System.NotSupportedException")));
        _collector.Traces.Add(Trace(new(FakeQueue.Queue, 9, 4), null, Bug("System.KeyNotFoundException")));

        var (code, output, _) = await Cli("9");

        Assert.Equal(0, code);
        Assert.Contains($"threw System.ArgumentOutOfRangeException: internal (trace {first})", output, StringComparison.Ordinal);
        Assert.Contains($"threw JobRetryException: internal (trace {shared})", output, StringComparison.Ordinal);
        foreach (var never in new[] { "System.Secret", "System.TimeoutException", "System.InvalidOperationException", "System.FormatException", "System.NotSupportedException", "System.KeyNotFoundException" })
        {
            Assert.DoesNotContain(never, output, StringComparison.Ordinal);
        }
    }

    private static DevOutcome Bug(string? thrown) => new(DevStatus.Failed, LeveeErrors.Internal, null, null, null, thrown);

    private static DevTrace Trace(DevJobRun? job, string? trace, DevOutcome outcome, DevCallKind kind = DevCallKind.Job) =>
        new(Guid.NewGuid().ToString("N"), trace, null, null, "notes.create", kind, "job", new DevPrincipal("ada", DevPrincipalKind.Member, "acme"), Now, 1, [], [], [], outcome)
        {
            Job = job,
        };

    [Fact]
    public async Task Dev_jobs_retry_says_what_oxbow_left_the_job_as()
    {
        _queue.Client.Rows.Add(Row(6, JobState.Discarded));

        var (code, output, _) = await Cli("retry", "6");

        Assert.Equal(0, code);
        Assert.StartsWith("Job 6 (CreateNote) is pending now", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "retry" }, "takes the job's id")]
    [InlineData(new[] { "retry", "x" }, "isn't a job's id")]
    [InlineData(new[] { "-3" }, "isn't a job's id")]
    [InlineData(new[] { "1", "2" }, "takes a job's id, or retry and its id")]
    public async Task Dev_jobs_given_what_isnt_an_id_says_what_it_takes(string[] args, string said)
    {
        var (code, _, error) = await Cli(args);

        Assert.Equal(1, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
        Assert.Equal(0, _queue.Client.Retries);
    }

    [Fact]
    public async Task Dev_jobs_retry_of_a_running_job_heard_from_lately_says_why_not()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running));

        var (code, _, error) = await Cli("retry", "4");

        Assert.Equal(1, code);
        Assert.Contains("isn't stuck and no rescue was requested", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dev_jobs_retry_of_a_stuck_job_asks_for_a_rescue_of_the_attempt_it_read_and_says_who_applies_it()
    {
        var attempted = Now.AddMinutes(-10);
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: attempted));

        var (code, output, _) = await Cli("retry", "4");

        Assert.Equal(0, code);
        Assert.StartsWith("Job 4 (CreateNote) is stuck on attempt 1 of 3: rescue requested; the app's leader applies it within ~30 s, once the app's Host runs and leads the queue",
            output, StringComparison.Ordinal);
        Assert.Equal(attempted, _queue.Client.Rescues.Single().AttemptedAt);

        (code, output, _) = await Cli("4");

        Assert.Equal(0, code);
        Assert.Contains("  rescue requested; the app's leader applies it", output, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet levee dev jobs retry 4", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dev_jobs_with_a_stuck_jobs_id_says_a_retry_asks_the_rescuer()
    {
        _queue.Client.Rows.Add(Row(4, JobState.Running, attempted: Now.AddMinutes(-10)));

        var (_, output, _) = await Cli("4");

        Assert.Contains("dotnet levee dev jobs retry 4 asks Oxbow's rescuer to take it back.", output, StringComparison.Ordinal);
    }

    private static string Inspected(DevDatabase.Names names, bool running = true) => $$"""
        [{
          "Name": "/{{names.Container}}",
          "State": { "Running": {{(running ? "true" : "false")}} },
          "HostConfig": { "PortBindings": { "5432/tcp": [{ "HostIp": "127.0.0.1", "HostPort": "5999" }] } },
          "Mounts": [{ "Type": "volume", "Name": "{{names.Volume}}", "Destination": "/var/lib/postgresql/data" }],
          "Config": { "Labels": {
            "levee.dev": "postgres", "levee.dev.app": "{{names.App}}", "levee.dev.checkout": {{JsonSerializer.Serialize(names.Checkout)}},
            "levee.dev.machine": "{{names.Machine}}" } }
        }]
        """;

    /// <summary>docker as dev asks it, answering one container's inspection.</summary>
    private sealed class NoDocker(string? inspected = null) : DevDatabase.IDocker
    {
        public Task<(int Code, string Said)> RunAsync(IReadOnlyList<string> args, CancellationToken ct) =>
            Task.FromResult(inspected is not null && args is ["container", "inspect", ..] ? (0, inspected) : (1, $"Error: No such container: {args[^1]}"));
    }

    private sealed class FakeQueue : IDevQueue
    {
        public const string Queue = "127.0.0.1:5432/app";

        public FakeClient Client { get; } = new();

        public int Forgotten { get; private set; }

        public Task<DevOpenQueue> OpenAsync(CancellationToken ct) => Task.FromResult(new DevOpenQueue(Client, Queue));

        public void Forget() => Forgotten++;
    }

    /// <summary>Oxbow's client as the collector uses it: its reads and its retry over rows in memory, as Oxbow pages them.</summary>
    private sealed class FakeClient : IOxbowClient
    {
        public List<JobRow> Rows { get; } = [];

        public List<JobListQuery> Asked { get; } = [];

        public int Retries { get; private set; }

        public Func<long, JobRow?>? Retried { get; set; }

        public List<(long Id, DateTimeOffset AttemptedAt, TimeSpan QuietFor)> Rescues { get; } = [];

        /// <summary>What Oxbow answers a rescue with, given the job its retry left; by default, as Oxbow records one over <see cref="Rows"/>.</summary>
        public Func<JobRow?, JobRow?>? Rescued { get; set; }

        public Exception? Failing { get; set; }

        public Task<JobListResult> ListAsync(JobListQuery query, CancellationToken cancellationToken = default)
        {
            if (Failing is not null)
            {
                throw Failing;
            }
            Asked.Add(query);
            var matching = Rows.Where(r => query.States is null || query.States.Contains(r.State));
            var ordered = query.Descending ? matching.OrderByDescending(r => r.Id) : matching.OrderBy(r => r.Id);
            var after = query.Cursor is { } cursor ? long.Parse(cursor, System.Globalization.CultureInfo.InvariantCulture) : (long?)null;
            var page = ordered.Where(r => after is null || (query.Descending ? r.Id < after : r.Id > after)).Take(query.Limit + 1).ToList();
            return Task.FromResult(page.Count > query.Limit
                ? new JobListResult(page[..query.Limit], page[query.Limit - 1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : new JobListResult(page, null));
        }

        public Task<JobRow?> GetAsync(long id, CancellationToken cancellationToken = default) =>
            Failing is not null ? throw Failing : Task.FromResult(Rows.FirstOrDefault(r => r.Id == id));

        public Task<JobRow?> RetryAsync(long id, CancellationToken cancellationToken = default)
        {
            if (Retried is { } retried)
            {
                Retries++;
                return Task.FromResult(retried(id));
            }
            if (Rows.FirstOrDefault(r => r.Id == id) is not { } row)
            {
                return Task.FromResult<JobRow?>(null);
            }
            Retries++;
            return Task.FromResult<JobRow?>(row.State == JobState.Running ? row : Row(row.Id, JobState.Available, row.Kind, row.Args.GetRawText(), row.Metadata.GetRawText(),
                errors: row.Errors, attempt: row.Attempt));
        }

        public Task<JobRow?> RequestRescueAsync(long id, DateTimeOffset attemptedAt, TimeSpan quietFor, CancellationToken cancellationToken = default)
        {
            Rescues.Add((id, attemptedAt, quietFor));
            var at = Rows.FindIndex(r => r.Id == id);
            var row = at < 0 ? null : Rows[at];
            if (Rescued is { } rescued)
            {
                return Task.FromResult(rescued(row));
            }
            if (row is not { State: JobState.Running } || row.AttemptedAt != attemptedAt || DevJobs.LastSeen(row) is not { } seen || DateTimeOffset.UtcNow - seen < quietFor)
            {
                return Task.FromResult(row);
            }
            var request = $$$"""{"oxbow:rescue_requested":{"attempted_at":"{{{attemptedAt:O}}}","quiet_since":"{{{seen:O}}}","at":"{{{DateTimeOffset.UtcNow:O}}}"}}""";
            Rows[at] = Row(row.Id, row.State, row.Kind, row.Args.GetRawText(), request, row.AttemptedAt, row.Errors, row.Attempt);
            return Task.FromResult<JobRow?>(Rows[at]);
        }

        public Task<InsertResult> InsertAsync<TArgs>(TArgs args, InsertOptions? options = null, CancellationToken cancellationToken = default)
            where TArgs : IJobArgs => throw new NotSupportedException();

        public Task<IReadOnlyList<InsertResult>> InsertManyAsync(IEnumerable<InsertManyItem> items, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> InsertManyFastAsync(IEnumerable<InsertManyItem> items, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BatchInsertResult> InsertBatchAsync(IEnumerable<InsertManyItem> items, BatchOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Batch?> GetBatchAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<JobRow?> CancelAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<JobRow?> DeleteAsync(long id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CancelManyResult> CancelManyAsync(JobFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<RetryManyResult> RetryManyAsync(JobFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> DeleteManyAsync(JobFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task PauseQueueAsync(string queue, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task ResumeQueueAsync(string queue, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
