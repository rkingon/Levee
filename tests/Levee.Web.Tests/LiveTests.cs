using System.Text.Json;
using System.Text.RegularExpressions;
using Levee.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WebSample.Contracts;

namespace Levee.Web.Tests;

/// <summary>
/// A live page follows a subscription through the platform's client: what it yields as it opens is what the page shows
/// already, and what changes after is pushed, rendered as the page's caller, or signalled, once for a burst.
/// </summary>
public sealed class LiveTests
{
    private static readonly SseEvent Notes = new("notes");

    private static readonly FragmentUrl List = FragmentUrl.FromRoute(typeof(PushedNotes), "/{tenant}/notes", FragmentMethod.Get, "acme");

    private const string Following = "event: following\ndata:\n\n";

    private const string NotesJson = """[{"id":"5f0c3f4e-58b4-4e2c-9e8a-2f6f9c1b8a10","text":"Ship it","createdAt":"2026-11-29T09:00:00Z"}]""";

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
    public async Task What_it_yields_as_it_opens_the_page_has_so_opening_it_sends_nothing()
    {
        var (body, http, platform) = await Stream("event: keepalive\ndata:\n\n" + Note("1") + Note("2") + Following,
            client => client.Live(new WatchNotes("acme"), LiveEvent.Push(Notes, List)));

        Assert.Equal("text/event-stream", http.Response.ContentType);
        Assert.Contains("retry: 5000", body, StringComparison.Ordinal);
        // An id, which the browser sends back as it opens the stream again itself.
        Assert.Contains("id: levee", body, StringComparison.Ordinal);
        Assert.DoesNotContain("event: notes", body, StringComparison.Ordinal);
        Assert.Equal("/ops/notes.watch/events", Assert.Single(platform.Sent).RequestUri!.AbsolutePath);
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

    [Fact]
    public async Task Refused_as_it_opens_it_answers_as_a_failure()
    {
        var platform = new FakePlatform(_ => FakePlatform.Refused(Error.Unauthenticated("Sign in first.")));
        var http = Http.Context();

        await platform.Client(LeveeCatalog.Catalog).Live(new WatchNotes("acme"), LiveEvent.Changed(Notes)).ExecuteAsync(http);

        Assert.Equal(401, http.Response.StatusCode);
        Assert.Equal("", Http.Body(http));
    }

    private static string Closed(string body) =>
        body[(body.IndexOf("event: levee:closed\ndata: ", StringComparison.Ordinal) + "event: levee:closed\ndata: ".Length)..].Split('\n')[0];
}

/// <summary>A fragment as a web writes one: it sends through the client as the request's caller, the HttpContext cascaded to it.</summary>
public sealed class PushedNotes : ComponentBase
{
    [CascadingParameter] public HttpContext Http { get; set; } = null!;

    [Inject] public LeveeClient Platform { get; set; } = null!;

    [Parameter] public string Tenant { get; set; } = "";

    private IReadOnlyList<NoteView> _notes = [];

    protected override async Task OnInitializedAsync() =>
        _notes = await Platform.SendAsync(new ListNotes(Tenant), Http.RequestAborted).OrFail();

    protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "ul");
        builder.AddAttribute(1, "data-tenant", Tenant);
        foreach (var note in _notes)
        {
            builder.OpenElement(2, "li");
            builder.AddContent(3, note.Text);
            builder.CloseElement();
        }
        builder.CloseElement();
    }
}
