using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// What a live page's stream sends for one item: an event named for what changed, which elements re-fetch on
/// (<c>&lt;HxRegion Live="@NoteEvents.Changed"&gt;</c>), or HTML made as it streams, which one swaps (<c>sse-swap="message"</c>).
/// </summary>
/// <param name="Name">The event's name, as <c>sse-swap</c> and an <see cref="SseEvent"/> name it.</param>
/// <param name="Data">What it carries: HTML, or the key of what changed.</param>
public readonly record struct LiveEvent(string Name, string Data)
{
    /// <summary>Something changed: elements listening for <paramref name="name"/> fetch what they show again, from the server.</summary>
    public static LiveEvent Changed(string name, string? key = null) =>
        // A browser drops an event with no data, so a change with no key carries its name.
        new(name, string.IsNullOrEmpty(key) ? name : key);

    /// <summary>HTML made as the stream goes (a message as it's written), swapped where <c>sse-swap</c> names <paramref name="name"/>.</summary>
    public static LiveEvent Html(string name, string html) => new(name, html);
}

/// <summary>A page that follows a subscription, as the page's caller, over one stream of server-sent events.</summary>
[Brief("A live screen",
    Shape = "In a web, one stream per page: an endpoint answering LeveeClient.Live(subscription, item => LiveEvent.Changed(\"notes\", key)), the page's markup hx-ext=\"sse\" sse-connect to it, and what it shows a <HxRegion Get=\"@NoteList.For(Tenant)\" Live=\"@NoteEvents.Changed\"> that fetches it again on the event, named once as an SseEvent (new(\"notes\")) for both. The server renders what changed; the stream only says that it did.",
    Index = "in a web, `LeveeClient.Live(subscription, ...)` and `sse-connect`",
    Doc = "docs/web.md#Live pages")]
public static class LeveeLive
{
    /// <summary>
    /// Opens <paramref name="subscription"/> through the platform, as this request's caller (the client's handler forwards
    /// its credentials), and streams each item to the browser as the event <paramref name="each"/> makes of it, for htmx's SSE
    /// extension (<c>hx-ext="sse" sse-connect="…"</c>): one stream per page. Refused as it opens, it's answered as
    /// <see cref="LeveeResults.Failure(Error)"/>. Ended for a reason that may pass (the platform out of reach), the browser opens
    /// it again, and reads it whole again; ended for good (the caller signed out or lost access, a recheck's refusal), its last
    /// event is <c>levee:closed</c> with the problem, and the browser doesn't open it again.
    /// </summary>
    public static IResult Live<TItem>(this LeveeClient client, ISubscription<TItem> subscription, Func<TItem, CancellationToken, ValueTask<LiveEvent>> each)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(each);
        return new LiveResult<TItem>(client, subscription, each);
    }

    /// <summary>As the other overload, for an event made without waiting (a name each item changes).</summary>
    public static IResult Live<TItem>(this LeveeClient client, ISubscription<TItem> subscription, Func<TItem, LiveEvent> each)
    {
        ArgumentNullException.ThrowIfNull(each);
        return client.Live(subscription, (item, _) => ValueTask.FromResult(each(item)));
    }

    private sealed class LiveResult<TItem>(LeveeClient client, ISubscription<TItem> subscription, Func<TItem, CancellationToken, ValueTask<LiveEvent>> each) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var options = httpContext.RequestServices.GetService<IOptions<LeveeWebOptions>>()?.Value ?? new LeveeWebOptions();
            // Kestrel waits for open requests as it stops, and a stream never finishes on its own.
            var stopping = httpContext.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(httpContext.RequestAborted, stopping);
            var opened = await client.SubscribeAsync(subscription, ended.Token);
            if (!opened.IsSuccess)
            {
                await LeveeResults.Failure(opened.Error!).ExecuteAsync(httpContext);
                return;
            }
            await using var stream = opened.Value;
            await TypedResults.ServerSentEvents(Events(stream, httpContext, options, ended.Token)).ExecuteAsync(httpContext);
        }

        private async IAsyncEnumerable<SseItem<string>> Events(LeveeSubscription<TItem> stream, HttpContext http, LeveeWebOptions options,
            [EnumeratorCancellation] CancellationToken ct)
        {
            // Something now, so the status goes out as the stream opens; a browser ignores an event with no data.
            yield return new SseItem<string>("", "levee:keepalive") { ReconnectionInterval = options.LiveRetry };
            await using var items = stream.GetAsyncEnumerator(ct);
            var next = items.MoveNextAsync().AsTask();
            try
            {
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var keepAlive = Task.Delay(options.LiveKeepAlive, idle.Token);
                    if (await Task.WhenAny(next, keepAlive) != next)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            yield break;
                        }
                        yield return new SseItem<string>("", "levee:keepalive");
                        continue;
                    }
                    await idle.CancelAsync();
                    SseItem<string>? last = null;
                    bool more;
                    try
                    {
                        more = await next;
                    }
                    catch (OperationFailedException failed)
                    {
                        more = false;
                        // A failure that may pass ends the stream, and the browser opens it again; one that won't closes it for good.
                        last = failed.Error.Transient ? null : Closed(failed.Error, http);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        yield break;
                    }
                    if (!more)
                    {
                        if (last is { } closed)
                        {
                            yield return closed;
                        }
                        yield break;
                    }
                    var made = await each(items.Current, ct);
                    yield return new SseItem<string>(made.Data, made.Name);
                    next = items.MoveNextAsync().AsTask();
                }
            }
            finally
            {
                // The enumerator isn't disposed under a read still running: the request's end has cancelled it.
                try
                {
                    await next;
                }
                catch (Exception e) when (e is OperationCanceledException or OperationFailedException)
                {
                }
            }
        }

        private static SseItem<string> Closed(Error error, HttpContext http) =>
            new(JsonSerializer.Serialize(ProblemView.From(error, System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier), LeveeJson.Options),
                Web.Events.Closed);
    }
}
