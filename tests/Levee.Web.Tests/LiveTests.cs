using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A live page follows a subscription through the platform's client: what it yields as it opens is skipped, what changed
/// since the page's first paint is pushed once it follows (and nothing when nothing did), and what changes after is pushed,
/// rendered as the page's caller, or signalled, once for a burst.
/// </summary>
public sealed class LiveTests
{
    private static readonly SseEvent Notes = new("notes");

    private static readonly FragmentUrl List = FragmentUrl.FromRoute(typeof(PushedNotes), "/{tenant}/notes", FragmentMethod.Get, "acme");

    private const string Following = "event: following\ndata:\n\n";

    private const string NotesJson = """[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}]""";

    private const string WrittenSinceJson = """[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"},{"id":"9a2e0c1b-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Written since","createdAt":"2026-11-29T09:05:00Z"}]""";

    /// <summary>What a page whose list loaded <paramref name="json"/> says it showed, on its stream's URL.</summary>
    private static Action<HttpRequest> Showed(string json) => request => request.QueryString = new QueryString(
        $"?{FirstPaint.Key}={Uri.EscapeDataString($"notes:{FirstPaint.Digest<IReadOnlyList<NoteView>>(JsonSerializer.Deserialize<List<NoteView>>(json, LeveeJson.Options)!)}")}");

    private static async Task<(string Body, HttpContext Http, FakePlatform Platform)> Stream(string events, Func<LeveeClient, IResult> live,
        Action<HttpRequest>? request = null, Func<HttpRequestMessage, HttpResponseMessage>? answer = null)
    {
        var platform = new FakePlatform(r => r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
            ? FakePlatform.Events(events)
            : answer?.Invoke(r) ?? FakePlatform.Json(NotesJson));
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client).AddOptions<LeveeWebOptions>().Configure(o => o.LiveRetry = TimeSpan.FromSeconds(5)));
        request?.Invoke(http.Request);
        await live(client).ExecuteAsync(http);
        return (Http.Body(http), http, platform);
    }

    private static string Note(string text) =>
        $"data: {{\"id\":\"{Guid.NewGuid()}\",\"text\":\"{text}\",\"createdAt\":\"2026-11-29T09:00:00Z\"}}\n\n";

    private static int Count(string body, string what) => Regex.Count(body, Regex.Escape(what));

    [Fact]
    public async Task Opened_by_a_page_that_shows_what_is_it_sends_nothing()
    {
        var (body, http, platform) = await Stream("event: keepalive\ndata:\n\n" + Note("1") + Note("2") + Following,
            client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), Showed(NotesJson));

        Assert.Equal("text/event-stream", http.Response.ContentType);
        Assert.Contains("retry: 5000", body, StringComparison.Ordinal);
        // An id, which the browser sends back as it opens the stream again itself.
        Assert.Contains("id: levee", body, StringComparison.Ordinal);
        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        // What it opened with is skipped; the list is read once, as it follows, to know the page is current.
        Assert.Equal(["/ops/notes.watch/events", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task What_committed_between_the_pages_render_and_the_streams_opening_is_pushed_once_it_follows()
    {
        var (body, _, _) = await Stream(Note("1") + Following, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            Showed(NotesJson), answer: _ => FakePlatform.Json(WrittenSinceJson));

        Assert.Equal(1, Count(body, "event: notes"));
        Assert.Contains("<li>Written since</li>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_that_says_nothing_of_what_it_showed_is_pushed_once_as_the_stream_follows()
    {
        var (body, _, _) = await Stream(Note("1") + Following, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));

        Assert.Equal(1, Count(body, "event: notes"));
    }

    [Fact]
    public async Task Catching_up_and_a_change_that_comes_with_it_are_one_push()
    {
        var (body, _, platform) = await Stream(Note("1") + Following + Note("2"), client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            Showed(NotesJson));

        // The change sends it, whatever the page showed: one render, one push.
        Assert.Equal(1, Count(body, "event: notes"));
        Assert.Equal(["/ops/notes.watch/events", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task Following_with_no_item_still_catches_the_page_up()
    {
        // The platform's stream held open after it follows, with nothing more to say.
        var held = new System.IO.Pipelines.Pipe();
        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Note("1") + Following), TestContext.Current.CancellationToken);
        var platform = new FakePlatform(r => r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
            ? new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(held.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } }
            : FakePlatform.Json(WrittenSinceJson));
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client));
        var body = new Heard("event: notes");
        http.Response.Body = body;
        Showed(NotesJson)(http.Request);
        using var ended = new CancellationTokenSource();
        http.RequestAborted = ended.Token;

        var streaming = client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)).ExecuteAsync(http);
        await body.Written.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await ended.CancelAsync();
        await held.Writer.CompleteAsync();
        await streaming;

        Assert.Contains("<li>Written since</li>", Http.Body(http), StringComparison.Ordinal);
    }

    private const string Position0 = "event: position\ndata: position\nid: P0\n\n";

    private const string Position1 = "event: position\ndata: position\nid: P1\n\n";

    /// <summary>A resumable stream's answer: what it says beside its items, as a Host that resumes it sends it.</summary>
    private static HttpResponseMessage Resumable(string events)
    {
        var response = FakePlatform.Events(events);
        response.Headers.Add("Levee-Resumes", "1");
        return response;
    }

    private static async Task<(string Body, FakePlatform Platform)> ResumableStream(string events, Func<LeveeClient, IResult> live, Action<HttpRequest>? request = null)
    {
        var platform = new FakePlatform(r => r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) ? Resumable(events) : FakePlatform.Json(NotesJson));
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client));
        http.Request.QueryString = new QueryString("?levee-resumes=1");
        request?.Invoke(http.Request);
        await live(client).ExecuteAsync(http);
        return (Http.Body(http), platform);
    }

    private static IResult Feed(LeveeClient client) => client.Live(new WatchNotes("acme"), note => LiveEvent.Html(Notes, $"<p>{note.Text}</p>"));

    [Fact]
    public async Task A_resumable_feed_sends_each_run_up_to_its_position_as_one_event_carrying_it()
    {
        var (body, _) = await ResumableStream(Note("1") + Note("2") + Position0 + Following + Note("3") + Position1, Feed);

        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        var runs = Regex.Matches(body, "event: levee/run\ndata: (.*)\nid: (.*)\n");
        Assert.True(runs.Count == 2, body);
        Assert.Equal(("P0", 2), (runs[0].Groups[2].Value, Regex.Count(runs[0].Groups[1].Value, "\"event\":\"notes\"")));
        Assert.Contains("<p>3", runs[1].Groups[1].Value, StringComparison.Ordinal);
        Assert.Equal("P1", runs[1].Groups[2].Value);
    }

    [Fact]
    public async Task A_resumable_feed_reopened_from_its_position_is_sent_only_what_came_since_and_a_reset_loads_its_page_again()
    {
        var (resumed, platform) = await ResumableStream("event: resumed\ndata: resumed\n\n" + Following + Note("3") + Position1, Feed,
            r => r.Headers["Last-Event-ID"] = "P0");
        var (reset, _) = await ResumableStream("event: reset\ndata: reset\nid:\n\n" + Note("1") + Position0, Feed, r => r.Headers["Last-Event-ID"] = "P0");
        var (fresh, _) = await ResumableStream(Note("1") + Position0, Feed, r => r.Headers["Last-Event-ID"] = "levee");

        Assert.Equal("P0", platform.Sent.Single().Headers.GetValues("Last-Event-ID").Single());
        Assert.Single(Regex.Matches(resumed, "event: levee/run"));
        Assert.DoesNotContain("<p>1", resumed, StringComparison.Ordinal);
        Assert.Contains("event: levee/reset", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("levee/run", reset, StringComparison.Ordinal);
        // Reopened with no position (broken off before its first): what it adds can't be told from what it showed.
        Assert.Contains("event: levee/reset", fresh, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_resumable_stream_reopened_keeps_the_browsers_position_until_a_run_moves_it_and_drops_what_no_position_covers()
    {
        var (brokenAgain, _) = await ResumableStream("event: resumed\ndata: resumed\n\n" + Following + Note("3"), Feed, r => r.Headers["Last-Event-ID"] = "P0");
        var (refused, _) = await ResumableStream("event: resumed\ndata: resumed\n\n" + Following + Note("4")
            + "event: error\ndata: " + FakePlatform.Problem(Error.Unavailable(LeveeErrors.ViewChanged, "Read as another role.")) + "\n\n", Feed,
            r => r.Headers["Last-Event-ID"] = "P0");

        // Broken off again before a position: the browser holds P0 still, and the run it was in the middle of isn't shown.
        Assert.Contains("id: P0", brokenAgain, StringComparison.Ordinal);
        Assert.DoesNotContain("id: levee", brokenAgain, StringComparison.Ordinal);
        Assert.DoesNotContain("levee/run", brokenAgain, StringComparison.Ordinal);
        // Read as another role: what it held for the old one is never sent.
        Assert.DoesNotContain("levee/run", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_resumable_run_past_its_bound_goes_at_once_with_no_position_however_fast_its_items_come()
    {
        var items = string.Concat(Enumerable.Range(0, 60).Select(_ => Note(new string('é', 3000))));
        var (body, _) = await ResumableStream(items + Position0, Feed);

        var runs = Regex.Matches(body, "event: levee/run\ndata: (.*)\nid: (.*)\n");
        Assert.True(runs.Count >= 2, body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("levee", runs[0].Groups[2].Value);
        Assert.Equal("P0", runs[^1].Groups[2].Value);
        Assert.All(runs.Take(runs.Count - 1), r => Assert.Equal("levee", r.Groups[2].Value));
    }

    [Fact]
    public async Task A_resumed_stream_with_nothing_since_signals_its_fetching_regions_once_at_the_position_the_browser_holds()
    {
        // The platform's stream held open once it's resumed, with nothing more to say.
        var held = new System.IO.Pipelines.Pipe();
        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes("event: resumed\ndata: resumed\n\n" + Following), TestContext.Current.CancellationToken);
        var platform = new FakePlatform(r =>
        {
            var answer = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(held.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } };
            answer.Headers.Add("Levee-Resumes", "1");
            return answer;
        });
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client));
        http.Request.QueryString = new QueryString("?levee-resumes=1");
        http.Request.Headers["Last-Event-ID"] = "P0";
        var body = new Heard("event: levee/run");
        http.Response.Body = body;
        using var ended = new CancellationTokenSource();
        http.RequestAborted = ended.Token;

        var streaming = client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)).ExecuteAsync(http);
        await body.Written.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await ended.CancelAsync();
        await held.Writer.CompleteAsync();
        await streaming;

        var runs = Regex.Matches(Http.Body(http), "event: levee/run\ndata: (.*)\nid: (.*)\n");
        var run = Assert.Single(runs);
        Assert.Equal(("""[{"event":"notes","data":"notes"}]""", "P0"), (run.Groups[1].Value, run.Groups[2].Value));
    }

    [Fact]
    public async Task A_resumable_run_whose_rendered_push_is_past_its_bound_goes_with_no_position()
    {
        var large = $$"""[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"{{new string('x', 300 * 1024)}}","createdAt":"2026-11-29T09:00:00Z"}]""";
        var platform = new FakePlatform(r => r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) ? Resumable(Note("1") + Position0 + Following) : FakePlatform.Json(large));
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client));
        http.Request.QueryString = new QueryString("?levee-resumes=1");

        await client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)).ExecuteAsync(http);

        var run = Assert.Single(Regex.Matches(Http.Body(http), "event: levee/run\ndata: .*\nid: (.*)\n"));
        Assert.Equal("levee", run.Groups[1].Value);
    }

    [Fact]
    public async Task A_feed_held_up_to_a_position_a_platform_cant_resume_from_loads_its_page_again()
    {
        var platform = new FakePlatform(r => FakePlatform.Events(Note("1") + Following));
        var client = platform.Client(LeveeCatalog.Catalog);
        var http = Http.Context(services: s => s.AddSingleton(client));
        http.Request.QueryString = new QueryString("?levee-resumes=1");
        http.Request.Headers["Last-Event-ID"] = "P0";

        await Feed(client).ExecuteAsync(http);

        var body = Http.Body(http);
        Assert.Contains("event: levee/reset", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<p>1", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_resumable_stream_to_a_runtime_that_doesnt_read_runs_is_sent_as_ever()
    {
        var (body, _) = await ResumableStream(Note("1") + Position0 + Following, Feed, r => r.QueryString = QueryString.Empty);

        Assert.Contains("event: notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("levee/run", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_resumable_pushed_region_is_caught_up_in_the_run_its_first_position_closes_and_not_again_when_resumed()
    {
        var (fresh, _) = await ResumableStream(Note("1") + Position0 + Following, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));
        var (resumed, _) = await ResumableStream("event: resumed\ndata: resumed\n\n" + Following + Position1,
            client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), r => r.Headers["Last-Event-ID"] = "P0");

        var run = Regex.Match(fresh, "event: levee/run\ndata: (.*)\nid: P0\n");
        Assert.True(run.Success, fresh);
        Assert.Contains("\"event\":\"notes\"", run.Groups[1].Value, StringComparison.Ordinal);
        Assert.Matches("event: levee/run\ndata: \\[\\]\nid: P1\n", resumed);
    }

    [Fact]
    public async Task A_stream_still_opening_as_the_web_stops_is_answered_unavailable()
    {
        var waits = new WaitingPlatform();
        var client = new LeveeClient(new HttpClient(waits) { BaseAddress = new Uri("http://platform") }, LeveeCatalog.Catalog, new LeveeClientOptions { Retries = 0 });
        using var stop = new CancellationTokenSource();
        var lifetime = new Stopping(stop);
        var http = Http.Context(services: s => s.AddSingleton(client).AddSingleton<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(lifetime));

        var streaming = client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)).ExecuteAsync(http);
        await waits.Waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        lifetime.StopApplication();
        await streaming.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(503, http.Response.StatusCode);
    }

    /// <summary>A platform whose stream doesn't answer until its request is cancelled.</summary>
    private sealed class WaitingPlatform : HttpMessageHandler
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _asked.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class Stopping(CancellationTokenSource stopping) : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => stopping.Cancel();
    }

    [Fact]
    public async Task A_pages_first_paint_says_on_its_streams_url_what_its_pushed_region_loaded()
    {
        var platform = new FakePlatform(_ => FakePlatform.Json(NotesJson));
        var html = await RenderPageAsync(platform.Client(LeveeCatalog.Catalog), b =>
        {
            b.OpenComponent<PushedNotes>(0);
            b.AddComponentParameter(1, nameof(PushedNotes.Tenant), "acme");
            b.CloseComponent();
        });

        var digest = FirstPaint.Digest<IReadOnlyList<NoteView>>(JsonSerializer.Deserialize<List<NoteView>>(NotesJson, LeveeJson.Options)!);
        Assert.Contains($"sse-connect=\"/acme/notes/live?levee-seen=notes%3A{digest}\"", html, StringComparison.Ordinal);
        Assert.Contains("<ul data-tenant=\"acme\"><li>Ship it</li></ul>", html, StringComparison.Ordinal);
        Assert.Single(platform.Sent);
    }

    [Fact]
    public async Task A_rendered_pushed_region_says_what_it_loaded_as_the_fragment_given_as_its_content_does()
    {
        var platform = new FakePlatform(_ => FakePlatform.Json(NotesJson));

        var html = await RenderPageAsync(platform.Client(LeveeCatalog.Catalog), null, rendered: true);

        var digest = FirstPaint.Digest<IReadOnlyList<NoteView>>(JsonSerializer.Deserialize<List<NoteView>>(NotesJson, LeveeJson.Options)!);
        Assert.Contains($"sse-connect=\"/acme/notes/live?levee-seen=notes%3A{digest}\"", html, StringComparison.Ordinal);
        Assert.Contains("<div sse-swap=\"notes\" hx-swap=\"morph:innerHTML\" hx-ext=\"morph\" data-levee-region><ul data-tenant=\"acme\"><li>Ship it</li></ul></div>", html, StringComparison.Ordinal);
        // Its stream's URL is written again once it loaded, which renders it again without loading it again.
        Assert.Single(platform.Sent);
    }

    [Fact]
    public async Task A_rendered_region_whose_load_fails_fails_its_pages_render_as_an_endpoints_would()
    {
        var forbidden = Error.Forbidden("access.tenant", "Not your tenant.");

        var failed = await Assert.ThrowsAsync<FragmentFailedException>(() =>
            RenderPageAsync(new FakePlatform(_ => FakePlatform.Refused(forbidden)).Client(LeveeCatalog.Catalog), null, rendered: true));

        Assert.Equal("access.tenant", failed.Error.Code);
    }

    [Fact]
    public async Task A_region_whose_content_isnt_its_fragment_says_nothing_so_its_stream_pushes_it()
    {
        var html = await RenderPageAsync(new FakePlatform(_ => FakePlatform.Json(NotesJson)).Client(LeveeCatalog.Catalog), b => b.AddMarkupContent(0, "<ul></ul>"));

        Assert.Contains("sse-connect=\"/acme/notes/live\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pushed_region_with_no_content_on_a_live_page_is_filled_by_its_stream_not_fetched()
    {
        var html = await RenderPageAsync(new FakePlatform(_ => FakePlatform.Json(NotesJson)).Client(LeveeCatalog.Catalog), null);

        Assert.Contains("<div sse-swap=\"notes\" hx-swap=\"morph:innerHTML\" hx-ext=\"morph\" data-levee-region></div>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_digest_is_of_the_data_as_the_wire_writes_it()
    {
        IReadOnlyList<NoteView> one = JsonSerializer.Deserialize<List<NoteView>>(NotesJson, LeveeJson.Options)!;
        IReadOnlyList<NoteView> again = JsonSerializer.Deserialize<List<NoteView>>(NotesJson, LeveeJson.Options)!;
        IReadOnlyList<NoteView> two = JsonSerializer.Deserialize<List<NoteView>>(WrittenSinceJson, LeveeJson.Options)!;

        Assert.Equal(FirstPaint.Digest(one), FirstPaint.Digest(again));
        Assert.NotEqual(FirstPaint.Digest(one), FirstPaint.Digest(two));
        Assert.Equal(new Dictionary<string, string> { ["notes"] = "abc", ["a:b"] = "def" }, FirstPaint.Read(new(["notes:abc", "a:b:def", "nothing", "empty:"])));
    }

    [Fact]
    public void Regions_following_one_event_that_showed_different_data_leave_it_unsaid()
    {
        var page = new FirstPaint(() => { });

        page.Showed(Notes, "a");
        page.Showed(new SseEvent("tally"), "t");
        Assert.Equal("/live?levee-seen=notes%3Aa&levee-seen=tally%3At", page.Url("/live"));
        page.Showed(Notes, "b");
        Assert.Equal("/live?x=1&levee-seen=tally%3At", page.Url("/live?x=1"));
    }

    private static ClaimsPrincipal Member(string subject) =>
        new(new ClaimsIdentity([new("sub", subject), new("tenant", "acme"), new("exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture))], "cookie"));

    [Fact]
    public void A_caller_is_who_their_claims_say_not_when_their_sign_in_was_refreshed()
    {
        Assert.Null(LiveCaller.Of(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Equal(LiveCaller.Of(Member("ada")), LiveCaller.Of(new(new ClaimsIdentity([new("tenant", "acme"), new("sub", "ada"), new("exp", "1")], "oidc"))));
        Assert.NotEqual(LiveCaller.Of(Member("ada")), LiveCaller.Of(Member("bea")));
        // Signed in by an identity that isn't the principal's first.
        Assert.Equal(LiveCaller.Of(Member("ada")), LiveCaller.Of(new ClaimsPrincipal([new ClaimsIdentity(), .. Member("ada").Identities])));
        Assert.Null(LiveCaller.Changed(LiveCaller.Of(Member("ada")), LiveCaller.Of(Member("ada"))));
        Assert.Equal(LeveeErrors.CallerChanged, LiveCaller.Changed(LiveCaller.Of(Member("ada")), null)?.Code);
    }

    [Theory]
    [InlineData("bea", "You signed in as someone else since this page opened")]
    [InlineData(null, "You signed out since this page opened")]
    public async Task Opened_for_a_page_rendered_for_someone_else_it_ends_saying_why_and_opens_nothing(string? now, string said)
    {
        var (body, _, platform) = await Stream(Following, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), request =>
        {
            request.QueryString = new QueryString($"?{LiveCaller.Key}={LiveCaller.Of(Member("ada"))}");
            request.HttpContext.User = now is null ? new() : Member(now);
        });

        Assert.StartsWith("event: levee:closed\ndata: ", body, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"live.caller_changed\"", body, StringComparison.Ordinal);
        Assert.Contains(said, body, StringComparison.Ordinal);
        Assert.Empty(platform.Sent);
    }

    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A stream held open as <paramref name="caller"/>, rechecked every <see cref="Recheck"/> on its own clock, and what it has
    /// written so far. Its first recheck is answered as <paramref name="answer"/> as it's written, as a browser answers it. It
    /// follows as it opens unless <paramref name="follows"/> is false; its fragments' loads are answered by <paramref name="load"/>,
    /// the page's first paint by default, and a change pushes <paramref name="onChange"/>, the list by default.
    /// </summary>
    private static async Task<(Task Streaming, Heard Body, CancellationTokenSource Ended, System.IO.Pipelines.Pipe Held, FakeTimeProvider Time)> Held(
        ClaimsPrincipal caller, string awaited, ClaimsPrincipal? answer = null, bool follows = true, Func<HttpResponseMessage>? load = null, LiveEvent[]? onChange = null)
    {
        var held = new System.IO.Pipelines.Pipe();
        if (follows)
        {
            await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Following), TestContext.Current.CancellationToken);
        }
        var platform = new FakePlatform(r => r.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
            ? new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(held.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } }
            : load?.Invoke() ?? FakePlatform.Json(NotesJson));
        var client = platform.Client(LeveeCatalog.Catalog);
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-06T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var http = Http.Context(services: s => s.AddSingleton(client).AddSingleton<TimeProvider>(time).AddOptions<LeveeWebOptions>().Configure(o => (o.LiveRecheck, o.Paths.LiveRecheck) = (Recheck, AppSignIn.LiveRecheck)));
        http.User = caller;
        var body = new Heard(awaited, answer is null ? null : said => LiveCaller.Answer(Token(said), answer));
        http.Response.Body = body;
        Showed(NotesJson)(http.Request);
        var ended = new CancellationTokenSource();
        http.RequestAborted = ended.Token;
        return (client.Live(new WatchNotes("acme"), onChange ?? [LiveEvent.Push(Notes, List)]).ExecuteAsync(http), body, ended, held, time);
    }

    /// <summary>
    /// Moves the stream's clock a recheck on until <paramref name="done"/>: a wait it's in fires, and one it hasn't begun yet starts
    /// from the moved clock, so no recheck depends on how fast the test thread runs.
    /// </summary>
    private static async Task Advancing(FakeTimeProvider time, Func<bool> done)
    {
        for (var waited = 0; !done(); waited += 20)
        {
            Assert.True(waited < 5_000, "It didn't come.");
            time.Advance(Recheck);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static string Said(Heard body) => System.Text.Encoding.UTF8.GetString(body.ToArray());

    private static string Token(string said) => Regex.Match(said, @"event: levee:recheck\ndata: /live/recheck\?token=([\w-]+)\n").Groups[1].Value;

    [Fact]
    public async Task Rechecked_the_browser_signed_in_as_someone_else_ends_the_stream_saying_why()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck", answer: Member("bea"));
        using var _ = ended;

        await Advancing(time, () => streaming.IsCompleted);
        await streaming;
        await held.Writer.CompleteAsync();

        var said = Said(body);
        Assert.EndsWith("\n\n", said, StringComparison.Ordinal);
        Assert.Contains("event: levee:closed\ndata: ", said[said.LastIndexOf("event: ", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("You signed in as someone else since this page opened", said, StringComparison.Ordinal);
    }

    /// <summary>A subscription that never pauses puts off neither a recheck nor the end an answer brings.</summary>
    [Fact]
    public async Task A_busy_stream_is_rechecked_on_time_and_sends_nothing_once_its_caller_changed()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck", answer: Member("bea"));
        using var _ = ended;
        using var busy = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var writing = Task.Run(async () =>
        {
            while (!busy.IsCancellationRequested)
            {
                // As fast as it's read: an item is always waiting.
                await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Note("busy"), 64))), CancellationToken.None);
            }
        }, CancellationToken.None);

        await Advancing(time, () => streaming.IsCompleted);
        await streaming;
        await busy.CancelAsync();
        await writing;
        await held.Writer.CompleteAsync();

        var said = Said(body);
        var closed = said.IndexOf("event: levee:closed", StringComparison.Ordinal);
        Assert.True(closed > 0, said);
        Assert.DoesNotContain("event: ", said[(closed + 1)..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rechecked_as_the_same_caller_it_goes_on_and_asks_again()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck", answer: Member("ada"));
        await Advancing(time, () => body.Written.IsCompleted);
        var first = Token(Said(body));

        await Advancing(time, () => Regex.Count(Said(body), "event: levee:recheck") >= 2);
        await ended.CancelAsync();
        await held.Writer.CompleteAsync();
        await streaming;
        ended.Dispose();

        Assert.DoesNotContain("levee:closed", Said(body), StringComparison.Ordinal);
        Assert.NotEqual(first, Token(Said(body)[(Said(body).IndexOf(first, StringComparison.Ordinal) + first.Length)..]));
    }

    [Fact]
    public async Task Unanswered_by_the_next_recheck_it_ends_for_the_browser_to_open_again_and_be_checked_as_it_opens()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck");
        using var _ = ended;

        await Advancing(time, () => streaming.IsCompleted);
        await streaming;
        await held.Writer.CompleteAsync();

        Assert.Equal(1, Regex.Count(Said(body), "event: levee:recheck"));
        Assert.DoesNotContain("levee:closed", Said(body), StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, Said(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Done_while_a_recheck_is_unanswered_it_ends_for_the_browser_to_open_again_and_be_checked_as_it_opens()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck");
        using var _ = ended;
        await Advancing(time, () => body.Written.IsCompleted);

        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes("event: completed\ndata: \n\n"), TestContext.Current.CancellationToken);
        await held.Writer.CompleteAsync();
        await streaming;

        Assert.DoesNotContain(LeveeEvents.Completed, Said(body), StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", Said(body), StringComparison.Ordinal);
    }

    /// <summary>
    /// Done before it followed as a recheck is out, its catch-up rendering as the browser answers: rendered as whoever the page
    /// was for, none of it is sent to someone else, nor once they signed out, and nothing more is rendered for them.
    /// </summary>
    [Theory]
    [InlineData("bea", false)]
    [InlineData(null, false)]
    [InlineData("ada", true)]
    public async Task Answered_as_its_last_push_renders_it_sends_that_push_only_to_the_same_caller(string? now, bool pushed)
    {
        var loads = 0;
        var rendering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new System.IO.Pipelines.Pipe();
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck", follows: false, load: () =>
        {
            if (Interlocked.Increment(ref loads) > 1)
            {
                return FakePlatform.Json(WrittenSinceJson);
            }
            rendering.TrySetResult();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(first.Reader.AsStream()) { Headers = { ContentType = new("application/json") } } };
        }, onChange: [LiveEvent.Push(Notes, List), LiveEvent.Push(new SseEvent("tally"), List)]);
        using var _ = ended;
        await Advancing(time, () => body.Written.IsCompleted);

        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Completed), TestContext.Current.CancellationToken);
        await held.Writer.CompleteAsync();
        await rendering.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        LiveCaller.Answer(Token(Said(body)), now is null ? new() : Member(now));
        await first.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(WrittenSinceJson), TestContext.Current.CancellationToken);
        await first.Writer.CompleteAsync();
        await streaming.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var said = Said(body);
        if (pushed)
        {
            Assert.Equal(2, loads);
            Assert.True(said.IndexOf("event: notes", StringComparison.Ordinal) is var push and >= 0 && push < said.IndexOf("event: tally", StringComparison.Ordinal));
            Assert.EndsWith(Done, said, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(1, loads);
            Assert.DoesNotContain("event: notes", said, StringComparison.Ordinal);
            Assert.DoesNotContain("event: tally", said, StringComparison.Ordinal);
            Assert.Equal(LeveeErrors.CallerChanged, JsonDocument.Parse(Closed(said)).RootElement.GetProperty("code").GetString());
            Assert.DoesNotContain(LeveeEvents.Completed, said, StringComparison.Ordinal);
        }
    }

    /// <summary>Answered as the browser takes a burst's first push, the rest of the burst, rendered for whoever it was, isn't sent.</summary>
    [Fact]
    public async Task Answered_between_a_bursts_pushes_it_sends_none_after()
    {
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: notes", answer: Member("bea"), follows: false,
            load: () => FakePlatform.Json(WrittenSinceJson), onChange: [LiveEvent.Push(Notes, List), LiveEvent.Push(new SseEvent("tally"), List)]);
        using var _ = ended;
        await Advancing(time, () => Said(body).Contains("event: levee:recheck", StringComparison.Ordinal));

        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Completed), TestContext.Current.CancellationToken);
        await held.Writer.CompleteAsync();
        await streaming.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var said = Said(body);
        var push = said.IndexOf("event: notes", StringComparison.Ordinal);
        Assert.True(push >= 0, said);
        Assert.DoesNotContain("event: tally", said, StringComparison.Ordinal);
        Assert.StartsWith("event: levee:closed", said[said.IndexOf("event: ", push + 1, StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.CallerChanged, JsonDocument.Parse(Closed(said)).RootElement.GetProperty("code").GetString());
    }

    /// <summary>A render refused for whoever the page was for isn't shown to someone else: the page loads again as who's there now.</summary>
    [Theory]
    [InlineData("bea", LeveeErrors.CallerChanged)]
    [InlineData("ada", "access.tenant")]
    public async Task Answered_as_its_last_push_is_refused_it_ends_as_the_caller_now_says(string now, string code)
    {
        var rendering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refusal = new System.IO.Pipelines.Pipe();
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: levee:recheck", follows: false, load: () =>
        {
            rendering.TrySetResult();
            return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StreamContent(refusal.Reader.AsStream()) { Headers = { ContentType = new("application/problem+json") } } };
        });
        using var _ = ended;
        await Advancing(time, () => body.Written.IsCompleted);

        await held.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Completed), TestContext.Current.CancellationToken);
        await held.Writer.CompleteAsync();
        await rendering.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        LiveCaller.Answer(Token(Said(body)), Member(now));
        await refusal.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(FakePlatform.Problem(Error.Forbidden("access.tenant", "Not your tenant."))), TestContext.Current.CancellationToken);
        await refusal.Writer.CompleteAsync();
        await streaming.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(code, JsonDocument.Parse(Closed(Said(body))).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task No_one_signed_in_sees_what_anyone_may_so_their_stream_asks_nothing()
    {
        var (streaming, body, ended, held, time) = await Held(new(), "event: notes");
        // Keep-alives past the one it may send as it opens: its own waits ran on past a recheck a signed-in caller would have been asked.
        await Advancing(time, () => Regex.Count(Said(body), "levee:keepalive") >= 3);
        await ended.CancelAsync();
        await held.Writer.CompleteAsync();
        await streaming;
        ended.Dispose();

        Assert.DoesNotContain("levee:recheck", Said(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pages_stream_url_says_whom_it_was_rendered_for()
    {
        var html = await RenderPageAsync(new FakePlatform(_ => FakePlatform.Json(NotesJson)).Client(LeveeCatalog.Catalog), b => b.AddMarkupContent(0, "<ul></ul>"), Member("ada"));

        Assert.Contains($"sse-connect=\"/acme/notes/live?{LiveCaller.Key}={LiveCaller.Of(Member("ada"))}\"", html, StringComparison.Ordinal);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var waited = 0; !done(); waited += 20)
        {
            Assert.True(waited < 5_000, "It didn't come.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_change_pushes_its_fragment_rendered_as_the_pages_caller_once_for_a_burst()
    {
        var (body, _, platform) = await Stream(Note("1") + Following + Note("2") + Note("3") + Note("4"),
            client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));

        Assert.Equal(1, Count(body, "event: notes"));
        Assert.Matches(@"event: notes\ndata: <ul data-tenant=""acme""><li>Ship it</li></ul>\n\n", body);
        Assert.Equal(["/ops/notes.watch/events", "/ops/notes.list"], platform.Sent.Select(r => r.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task A_change_signals_a_region_that_fetches_itself_again_once_for_a_burst()
    {
        var (body, _, _) = await Stream(Note("1") + Following + Note("2") + Note("3"),
            client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));

        Assert.Equal(1, Count(body, "event: notes\ndata: notes\n\n"));
    }

    [Fact]
    public async Task Opened_again_it_brings_the_page_up_to_date_once_with_what_it_missed()
    {
        var (body, _, _) = await Stream(Note("1") + Note("2") + Following,
            client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)), request => request.Headers["Last-Event-ID"] = "levee");
        var (reopened, _, _) = await Stream(Note("1") + Following,
            client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)), request => request.QueryString = new QueryString("?levee-reopened=1"));

        Assert.Equal(1, Count(body, "event: notes"));
        Assert.Equal(1, Count(reopened, "event: notes"));
    }

    [Fact]
    public async Task A_stream_whose_handler_watches_nothing_follows_from_its_first_item()
    {
        var (body, _, _) = await Stream(Following + Note("1"), client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));

        Assert.Equal(1, Count(body, "event: notes"));
    }

    [Fact]
    public async Task Html_made_as_it_streams_is_sent_for_every_item_the_ones_it_opens_with_too_each_as_it_came()
    {
        var (body, _, _) = await Stream(Note("7") + Following + Note("8"), client => client.Live(new WatchNotes("acme"), note => LiveEvent.Html(Notes, $"<li>{note.Text}</li>")));

        Assert.Contains("event: notes\ndata: <li>7</li>\n\n", body, StringComparison.Ordinal);
        Assert.Contains("event: notes\ndata: <li>8</li>\n\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signal_with_no_key_still_carries_data_so_a_browser_dispatches_it()
    {
        Assert.Equal("notes", LiveEvent.Changed(Notes).Data);
        Assert.Equal("5", LiveEvent.Changed(Notes, "5").Data);
        Assert.Throws<ArgumentException>(() => LiveEvent.Changed(default));
    }

    [Fact]
    public void A_push_is_of_a_fragment_a_region_fetches()
    {
        var post = FragmentUrl.FromRoute(typeof(PushedNotes), "/{tenant}/notes", FragmentMethod.Post, "acme");

        Assert.Throws<InvalidOperationException>(() => LiveEvent.Push(Notes, post));
        Assert.Throws<InvalidOperationException>(() => LiveEvent.Push(Notes, default));
    }

    [Fact]
    public async Task A_push_whose_fragment_is_refused_closes_the_stream_for_good_with_its_problem()
    {
        var refused = FakePlatform.Refused(Error.Forbidden("access.tenant", "Not your tenant."));

        var (body, _, _) = await Stream(Following + Note("1"), client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), answer: _ => refused);

        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        Assert.Equal("access.tenant", JsonDocument.Parse(Closed(body)).RootElement.GetProperty("code").GetString());
    }

    private static Func<HttpRequestMessage, HttpResponseMessage> StaleFor(int renders, Action counted) => _ =>
    {
        counted();
        return Interlocked.Decrement(ref renders) >= 0
            ? FakePlatform.Refused(Error.Conflict(LeveeErrors.Stale, "Changed under the read."))
            : FakePlatform.Json(NotesJson);
    };

    /// <summary>An item's push has no catch-up: its render, refused stale as a write commits under it, is made again while it's in hand.</summary>
    [Fact]
    public async Task An_items_push_whose_render_is_stale_is_rendered_again_with_no_later_item()
    {
        var renders = 0;

        var (body, _, _) = await Stream(Following + Note("1"), client => client.Live(new WatchNotes("acme"), _ => LiveEvent.Push(Notes, List)),
            answer: StaleFor(1, () => renders++));

        Assert.Equal(2, renders);
        Assert.Equal(1, Count(body, "event: notes\ndata: <ul"));
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_whose_push_renders_stale_is_pushed_once_it_renders()
    {
        var (body, _, _) = await Stream(Following + Note("1"), client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            answer: StaleFor(2, () => { }));

        Assert.Equal(1, Count(body, "event: notes\ndata: <ul"));
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
    }

    /// <summary>Stale every time, it isn't rendered on and on: the stream ends for the browser to open again, LiveRetry apart.</summary>
    [Fact]
    public async Task A_push_stale_every_time_ends_the_stream_for_the_browser_to_open_again_not_for_good()
    {
        var renders = 0;

        var (body, _, _) = await Stream(Following + Note("1") + Note("2"), client => client.Live(new WatchNotes("acme"), _ => LiveEvent.Push(Notes, List)),
            answer: StaleFor(int.MaxValue, () => renders++));

        Assert.Equal(3, renders);
        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
    }

    /// <summary>Stale as the browser comes due to be asked who it is, the push isn't rendered again for whoever it was.</summary>
    [Fact]
    public async Task A_push_stale_as_a_recheck_comes_due_isnt_rendered_again_and_the_browser_opens_the_stream_again()
    {
        var loads = 0;
        FakeTimeProvider? clock = null;
        var (streaming, body, ended, held, time) = await Held(Member("ada"), "event: notes", load: () =>
        {
            if (Interlocked.Increment(ref loads) == 1)
            {
                clock!.Advance(Recheck);
            }
            return FakePlatform.Refused(Error.Conflict(LeveeErrors.Stale, "Changed under the read."));
        });
        clock = time;
        using var _ = ended;

        for (var waited = 0; !streaming.IsCompleted; waited += 20)
        {
            Assert.True(waited < 5_000, "It didn't end.");
            time.Advance(TimeSpan.FromMilliseconds(50));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        await streaming;
        await held.Writer.CompleteAsync();

        Assert.Equal(1, loads);
        Assert.DoesNotContain("event: notes", Said(body), StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", Said(body), StringComparison.Ordinal);
    }

    /// <summary>Only a push's render is rendered again: a subscription that fails stale ends as any refusal does.</summary>
    [Fact]
    public async Task A_subscription_failing_stale_closes_the_stream_for_good_and_renders_nothing_again()
    {
        var stale = FakePlatform.Problem(Error.Conflict(LeveeErrors.Stale, "Changed under the read."));
        var renders = 0;

        var (body, _, _) = await Stream(Following + $"event: error\ndata: {stale}\n\n", client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            answer: _ =>
            {
                renders++;
                return FakePlatform.Json(NotesJson);
            });

        Assert.Equal(LeveeErrors.Stale, JsonDocument.Parse(Closed(body)).RootElement.GetProperty("code").GetString());
        Assert.Equal(0, renders);
    }

    [Fact]
    public async Task A_refusal_mid_stream_closes_it_for_good_with_its_problem()
    {
        var refused = FakePlatform.Problem(Error.Forbidden("access.tenant", "Not your tenant."));

        var (body, _, _) = await Stream(Following + Note("1") + $"event: error\ndata: {refused}\n\n", client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));

        Assert.Equal("access.tenant", JsonDocument.Parse(Closed(body)).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_failure_that_may_pass_ends_the_stream_so_the_browser_opens_it_again()
    {
        var down = FakePlatform.Problem(Error.Unavailable(LeveeErrors.StoreUnavailable, "Down."));

        var (body, _, _) = await Stream($"event: error\ndata: {down}\n\n", client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));

        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// The token a stream opened with expired: what changed before is sent, and the browser opens it again, shown nothing. A
    /// Web from before the code reads it by its kind, as any it doesn't know.
    /// </summary>
    [Theory]
    [InlineData(LeveeErrors.CredentialExpired)]
    [InlineData("stream.a_code_this_web_doesnt_know")]
    public async Task A_stream_whose_token_expired_sends_what_it_held_and_ends_for_the_browser_to_open_again(string code)
    {
        var expired = $"event: error\ndata: {FakePlatform.Problem(Error.Unavailable(code, "Open it again."))}\n\n";

        var (signalled, _, _) = await Stream(Following + Note("1") + expired, client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));
        var (fed, _, _) = await Stream(Following + Note("1") + expired, Feed);

        Assert.Equal((1, 1), (Count(signalled, "event: notes"), Count(fed, "event: notes")));
        Assert.All([signalled, fed], body => Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal));
        Assert.All([signalled, fed], body => Assert.DoesNotContain(LeveeEvents.Completed, body, StringComparison.Ordinal));
    }

    /// <summary>Access lost while the stream was closed: opened again, the page is told, not left trying a status that says nothing.</summary>
    [Theory]
    [InlineData(ErrorKind.Forbidden, true, 200)]
    [InlineData(ErrorKind.Forbidden, false, 403)]
    [InlineData(ErrorKind.Unauthenticated, true, 200)]
    [InlineData(ErrorKind.Unavailable, true, 503)]
    public async Task Refused_as_it_opens_again_it_closes_for_good_and_a_failure_that_may_pass_is_tried_again(ErrorKind kind, bool again, int status)
    {
        foreach (var reopened in new Action<HttpRequest>[] { r => r.Headers["Last-Event-ID"] = LeveeLive.NoPosition, r => r.QueryString = new QueryString($"?{LeveeLive.Reopened}=1") })
        {
            var platform = new FakePlatform(_ => FakePlatform.Refused(Error.Of(kind, "access.tenant", "Not your tenant.")));
            var http = Http.Context();
            if (again)
            {
                reopened(http.Request);
            }

            await platform.Client(LeveeCatalog.Catalog).Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)).ExecuteAsync(http);

            Assert.Equal(status, http.Response.StatusCode);
            if (status == 200)
            {
                Assert.Equal("access.tenant", JsonDocument.Parse(Closed(Http.Body(http))).RootElement.GetProperty("code").GetString());
            }
            else
            {
                Assert.Equal("", Http.Body(http));
            }
        }
    }

    private const string Completed = "event: completed\ndata: \n\n";

    private const string Done = "event: levee/completed\ndata: completed\n\n";

    [Fact]
    public async Task A_subscription_done_sends_what_changed_before_then_closes_the_browsers_stream_for_good()
    {
        var (pushed, _, _) = await Stream(Note("1") + Following + Note("2") + Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));
        var (quiet, _, _) = await Stream(Following + Completed, client => client.Live(new WatchNotes("acme"), note => LiveEvent.Html(Notes, $"<li>{note.Text}</li>")));

        Assert.EndsWith(Done, pushed, StringComparison.Ordinal);
        Assert.True(pushed.IndexOf("event: notes", StringComparison.Ordinal) is var push and >= 0 && push < pushed.IndexOf(Done, StringComparison.Ordinal));
        Assert.EndsWith(Done, quiet, StringComparison.Ordinal);
        Assert.DoesNotContain("event: notes", quiet, StringComparison.Ordinal);
    }

    /// <summary>What the page waited on finished as the stream opened: done before it followed, the page is still brought to what is.</summary>
    [Fact]
    public async Task A_subscription_done_before_it_followed_still_pushes_a_page_that_shows_what_was_once()
    {
        var (stale, _, _) = await Stream(Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), Showed(WrittenSinceJson));
        var (current, _, _) = await Stream(Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)), Showed(NotesJson));

        Assert.Equal(1, Count(stale, "event: notes"));
        Assert.EndsWith(Done, stale, StringComparison.Ordinal);
        Assert.DoesNotContain("event: notes", current, StringComparison.Ordinal);
        Assert.EndsWith(Done, current, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_that_just_stopped_or_failed_in_a_way_that_may_pass_isnt_done_so_the_browser_opens_it_again()
    {
        var down = FakePlatform.Problem(Error.Unavailable(LeveeErrors.StoreUnavailable, "Down."));

        var (stopped, _, _) = await Stream(Following + Note("1"), client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));
        var (failed, _, _) = await Stream(Following + $"event: error\ndata: {down}\n\n" + Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)));

        Assert.Contains("event: notes", stopped, StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, stopped, StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, failed, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", failed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscription_done_whose_last_push_fails_ends_as_that_failure_says()
    {
        var (refused, _, _) = await Stream(Following + Note("1") + Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            answer: _ => FakePlatform.Refused(Error.Forbidden("access.tenant", "Not your tenant.")));
        var (unreachable, _, _) = await Stream(Following + Note("1") + Completed, client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)),
            answer: _ => FakePlatform.Refused(Error.Unavailable(LeveeErrors.StoreUnavailable, "Down.")));

        Assert.Equal("access.tenant", JsonDocument.Parse(Closed(refused)).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(LeveeEvents.Completed, refused, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", unreachable, StringComparison.Ordinal);
        Assert.DoesNotContain(LeveeEvents.Completed, unreachable, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_as_it_opens_it_answers_as_a_failure()
    {
        var platform = new FakePlatform(_ => FakePlatform.Refused(Error.Unauthenticated("Sign in first.")));
        var http = Http.Context();

        await platform.Client(LeveeCatalog.Catalog).Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)).ExecuteAsync(http);

        Assert.Equal(401, http.Response.StatusCode);
        Assert.Equal("", Http.Body(http));
    }

    /// <summary>A page whose <see cref="HxLive"/> holds one pushed region, its content <paramref name="content"/>.</summary>
    private static async Task<string> RenderPageAsync(LeveeClient client, RenderFragment? content, ClaimsPrincipal? caller = null, bool rendered = false)
    {
        await using var services = new ServiceCollection().AddSingleton(client).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        void Region(RenderTreeBuilder b)
        {
            b.OpenComponent<HxRegion>(0);
            b.AddComponentParameter(1, nameof(HxRegion.Get), List);
            b.AddComponentParameter(2, nameof(HxRegion.Push), (SseEvent?)Notes);
            if (content is not null)
            {
                b.AddComponentParameter(3, nameof(HxRegion.ChildContent), content);
            }
            if (rendered)
            {
                b.AddComponentParameter(4, nameof(HxRegion.Rendered), true);
            }
            b.CloseComponent();
        }
        void Live(RenderTreeBuilder b)
        {
            b.OpenComponent<HxLive>(0);
            b.AddComponentParameter(1, nameof(HxLive.Stream), "/acme/notes/live");
            b.AddComponentParameter(2, nameof(HxLive.ChildContent), (RenderFragment)Region);
            b.CloseComponent();
        }
        // The page's request, as static rendering cascades it.
        var request = new DefaultHttpContext { User = caller ?? new() };
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<CascadingValue<HttpContext>>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(CascadingValue<HttpContext>.Value)] = request,
            [nameof(CascadingValue<HttpContext>.ChildContent)] = (RenderFragment)Live,
        }))).ToHtmlString());
    }

    /// <summary>A response's body that says when <paramref name="awaited"/> has been written to it, and tells <paramref name="heard"/> before the write returns.</summary>
    private sealed class Heard(string awaited, Action<string>? heard = null) : MemoryStream
    {
        private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();

        public Task Written => _written.Task;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (_gate)
            {
                base.Write(buffer.ToArray(), 0, buffer.Length);
                var said = System.Text.Encoding.UTF8.GetString(GetBuffer(), 0, (int)Length);
                if (said.Contains(awaited, StringComparison.Ordinal) && _written.TrySetResult())
                {
                    heard?.Invoke(said);
                }
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }
    }

    private static string Closed(string body) =>
        body[(body.IndexOf("event: levee:closed\ndata: ", StringComparison.Ordinal) + "event: levee:closed\ndata: ".Length)..].Split('\n')[0];
}

/// <summary>A fragment as a web writes one: it sends through the client as the request's caller, the HttpContext cascaded to it.</summary>
public sealed class PushedNotes : Fragment<IReadOnlyList<NoteView>>
{
    [Inject] public LeveeClient Platform { get; set; } = null!;

    [Parameter] public string Tenant { get; set; } = "";

    protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct);

    protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "ul");
        builder.AddAttribute(1, "data-tenant", Tenant);
        foreach (var note in Data)
        {
            builder.OpenElement(2, "li");
            builder.AddContent(3, note.Text);
            builder.CloseElement();
        }
        builder.CloseElement();
    }
}
