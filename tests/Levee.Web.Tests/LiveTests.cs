using System.Net;
using System.Text.Json;
using WebSample.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>A live page follows a subscription through the platform's client, and streams it to the browser one event per item.</summary>
public sealed class LiveTests
{
    private static async Task<(string Body, Microsoft.AspNetCore.Http.HttpContext Http, FakePlatform Platform)> Stream(Func<HttpRequestMessage, HttpResponseMessage> answer,
        Func<NoteView, LiveEvent>? each = null)
    {
        var platform = new FakePlatform(answer);
        var http = Http.Context(services: s => s.AddOptions<LeveeWebOptions>().Configure(o => o.LiveRetry = TimeSpan.FromSeconds(5)));
        await platform.Client(LeveeCatalog.Catalog).Live(new WatchNotes("acme"), each ?? (note => LiveEvent.Changed("notes", note.Text)))
            .ExecuteAsync(http);
        return (Http.Body(http), http, platform);
    }

    private static string Note(string text) =>
        $"data: {{\"id\":\"{Guid.NewGuid()}\",\"text\":\"{text}\",\"createdAt\":\"2026-11-29T09:00:00Z\"}}\n\n";

    [Fact]
    public async Task Each_item_is_an_event_elements_refetch_on_and_the_stream_says_how_soon_to_open_again()
    {
        var (body, http, platform) = await Stream(_ => FakePlatform.Events("event: keepalive\ndata:\n\n" + Note("1") + Note("2")));

        Assert.Equal("text/event-stream", http.Response.ContentType);
        Assert.Contains("retry: 5000", body, StringComparison.Ordinal);
        Assert.Contains("event: notes\ndata: 1\n\n", body, StringComparison.Ordinal);
        Assert.Contains("event: notes\ndata: 2\n\n", body, StringComparison.Ordinal);
        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
        Assert.Equal("/ops/notes.watch/events", Assert.Single(platform.Sent).RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Html_made_as_it_streams_is_an_event_a_swap_names()
    {
        var (body, _, _) = await Stream(_ => FakePlatform.Events(Note("7")), note => LiveEvent.Html("message", $"<li>{note.Text}</li>"));

        Assert.Contains("event: message\ndata: <li>7</li>\n\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_with_no_key_still_carries_data_so_a_browser_dispatches_it()
    {
        Assert.Equal("notes", LiveEvent.Changed("notes").Data);
        Assert.Equal("5", LiveEvent.Changed("notes", "5").Data);

        var (body, _, _) = await Stream(_ => FakePlatform.Events(Note("1")), _ => LiveEvent.Changed("notes"));

        Assert.Contains("event: notes\ndata: notes\n\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_mid_stream_closes_it_for_good_with_its_problem()
    {
        var refused = FakePlatform.Problem(Error.Forbidden("access.tenant", "Not your tenant."));

        var (body, _, _) = await Stream(_ => FakePlatform.Events(Note("1") + $"event: error\ndata: {refused}\n\n"));

        var closed = body[(body.IndexOf("event: levee:closed\ndata: ", StringComparison.Ordinal) + "event: levee:closed\ndata: ".Length)..].Split('\n')[0];
        Assert.Equal("access.tenant", JsonDocument.Parse(closed).RootElement.GetProperty("code").GetString());
        Assert.Contains("event: notes\ndata: 1", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_that_may_pass_ends_the_stream_so_the_browser_opens_it_again()
    {
        var down = FakePlatform.Problem(Error.Unavailable(LeveeErrors.StoreUnavailable, "Down."));

        var (body, _, _) = await Stream(_ => FakePlatform.Events($"event: error\ndata: {down}\n\n"));

        Assert.DoesNotContain("levee:closed", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_as_it_opens_it_answers_as_a_failure()
    {
        var (body, http, _) = await Stream(_ => FakePlatform.Refused(Error.Unauthenticated("Sign in first.")));

        Assert.Equal(401, http.Response.StatusCode);
        Assert.Equal("", body);
    }
}
