using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Levee.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// What a live page's stream sends as something changes: a fragment rendered as the page's caller and pushed, which the
/// region following it swaps in (<see cref="Push"/>); a signal, on which a region fetches itself again
/// (<see cref="Changed"/>); or HTML made as it streams, which a feed adds to its end (<see cref="Html"/>).
/// </summary>
public readonly record struct LiveEvent
{
    private LiveEvent(LiveEventKind kind, SseEvent @event, string? data, FragmentUrl fragment)
    {
        Kind = kind;
        Event = @event;
        Data = data;
        Fragment = fragment;
    }

    /// <summary>The stream's event it's sent as.</summary>
    public SseEvent Event { get; }

    /// <summary>What a signal or HTML carries; null for a push, whose HTML is rendered as it's sent.</summary>
    public string? Data { get; }

    /// <summary>The fragment a push renders; unset for the others.</summary>
    public FragmentUrl Fragment { get; }

    internal LiveEventKind Kind { get; }

    /// <summary>
    /// <paramref name="fragment"/>, a fragment a region fetches (<c>NoteList.For(tenant)</c>), rendered on the server as the
    /// page's caller each time something changes and sent as <paramref name="event"/>'s HTML, which the region following it
    /// (<c>&lt;HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed"&gt;</c>) morphs in: no fetch of its own.
    /// </summary>
    public static LiveEvent Push(SseEvent @event, FragmentUrl fragment)
    {
        Hx.Url(fragment, FragmentMethod.Get, nameof(LiveEvent), nameof(Push));
        return new(LiveEventKind.Push, Named(@event), null, fragment);
    }

    /// <summary>
    /// Something changed: a region following <paramref name="event"/> (<c>Live="@NoteEvents.Changed"</c>) fetches itself again.
    /// For a region whose fragment the stream can't render as it is (below).
    /// </summary>
    public static LiveEvent Changed(SseEvent @event, string? key = null)
    {
        var named = Named(@event);
        // A browser drops an event with no data, so a change with no key carries its name.
        return new(LiveEventKind.Changed, named, string.IsNullOrEmpty(key) ? named.Name : key, default);
    }

    /// <summary>HTML made as the stream goes (a reply as it's written), added to the end of the <see cref="HxFeed"/> following <paramref name="event"/>.</summary>
    public static LiveEvent Html(SseEvent @event, string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return new(LiveEventKind.Html, Named(@event), html, default);
    }

    private static SseEvent Named(SseEvent @event) =>
        @event.Name is null ? throw new ArgumentException("The event is unset: give it the stream's event, declared once (new SseEvent(\"notes\")).", nameof(@event)) : @event;
}

internal enum LiveEventKind
{
    Push,
    Changed,
    Html,
}

/// <summary>A page that follows a subscription, as the page's caller, over one stream of server-sent events.</summary>
[Brief("A live screen",
    Shape = "Start from dotnet levee generate live <Page> --from <Subscription>. One stream per page: LeveeClient.Live(subscription, LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant))); <HxLive Stream=\"...\"> around <HxRegion Get=\"@NoteList.For(Tenant)\" Push=\"@NoteEvents.Changed\" Rendered=\"true\" />, its first paint the list rendered with the page.",
    Index = "in a web, `LeveeClient.Live(subscription, LiveEvent.Push(...))` and `<HxLive>`",
    Doc = "docs/web.md#Live pages")]
public static class LeveeLive
{
    /// <summary>
    /// Opens <paramref name="subscription"/> through the platform, as this request's caller (the client's handler forwards
    /// its credentials), and sends <paramref name="onChange"/> each time it says something changed, for the page's
    /// <see cref="HxLive"/>: one stream per page. What it yields as it opens is skipped; once it follows, a push is sent
    /// only if its fragment's data isn't what the page's first paint showed (which <see cref="HxLive"/>'s URL carries), and
    /// a signal is sent once, so what committed before the stream opened is shown. Changes that come together (within
    /// <see cref="LeveeWebOptions.LiveCoalesce"/>) are sent once. Refused as it opens, it's answered as
    /// <see cref="LeveeResults.Failure(Error)"/>. Ended for a reason that may pass (the platform out of reach), the browser
    /// opens it again and is sent <paramref name="onChange"/> once it follows, for what changed meanwhile; ended for good (the
    /// caller signed out or lost access, a recheck's refusal), its last event is <c>levee:closed</c> with the problem, and
    /// the browser doesn't open it again; done (the subscription's handler ended its stream), its last event, after what
    /// changed before, closes it with nothing shown. Held to the browser's caller as well as to its credential: it won't
    /// open as anyone but whom the page was rendered for, and every <see cref="LeveeWebOptions.LiveRecheck"/> it asks the
    /// browser who's signed in there now, ending with <see cref="LeveeErrors.CallerChanged"/> when it's someone else or no one.
    /// </summary>
    public static IResult Live<TItem>(this LeveeClient client, ISubscription<TItem> subscription, params LiveEvent[] onChange)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(onChange);
        if (onChange.Length == 0)
        {
            throw new ArgumentException("A live page's stream sends something on a change: LiveEvent.Push(NoteEvents.Changed, NoteList.For(tenant)).", nameof(onChange));
        }
        return new LiveResult<TItem>(client, subscription, [.. onChange], null);
    }

    /// <summary>
    /// As the other overload, sending what <paramref name="each"/> makes of every item, those it yields as it opens too: HTML
    /// made as it streams (<see cref="LiveEvent.Html"/>), which an <see cref="HxFeed"/> adds as it comes, for a page that
    /// shows only what the stream sends. Signals and pushes in a burst are sent once; each HTML as it came.
    /// </summary>
    public static IResult Live<TItem>(this LeveeClient client, ISubscription<TItem> subscription, Func<TItem, CancellationToken, ValueTask<LiveEvent>> each)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(each);
        return new LiveResult<TItem>(client, subscription, null, each);
    }

    /// <summary>As the other overload, for an event made without waiting.</summary>
    public static IResult Live<TItem>(this LeveeClient client, ISubscription<TItem> subscription, Func<TItem, LiveEvent> each)
    {
        ArgumentNullException.ThrowIfNull(each);
        return client.Live(subscription, (item, _) => ValueTask.FromResult(each(item)));
    }

    /// <summary>What the runtime adds to a stream's URL when it opens one anew after it failed, as a browser's own reopening sends <c>Last-Event-ID</c>.</summary>
    internal const string Reopened = "levee-reopened";

    /// <summary>What the runtime adds to every stream's URL it opens: it reads a resumable stream's runs and resets.</summary>
    internal const string Resumes = "levee-resumes";

    /// <summary>The position the runtime last read, on the URL of a stream it opens anew, as a browser's own reopening sends <c>Last-Event-ID</c>.</summary>
    internal const string After = "levee-after";

    /// <summary>The id a stream holding no position sends, which the browser sends back as it opens it again: reopened, from nowhere.</summary>
    internal const string NoPosition = "levee";

    /// <summary>A resumable stream's events up to a position, as one event the runtime unpacks: the browser has all of them or none.</summary>
    internal const string Run = "levee/run";

    /// <summary>A resumable feed's reset: what the page shows can't be brought forward, so it loads again.</summary>
    internal const string Reset = "levee/reset";

    /// <summary>How much a run holds back for its position before it's sent with none, the browser then holding no position.</summary>
    internal const int MostRun = 256 * 1024;

    /// <summary>What each event costs a run beside its data: its name and the JSON around them.</summary>
    private const int Overhead = 64;

    private sealed class LiveResult<TItem>(LeveeClient client, ISubscription<TItem> subscription, IReadOnlyList<LiveEvent>? onChange,
        Func<TItem, CancellationToken, ValueTask<LiveEvent>>? each) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var options = httpContext.RequestServices.GetService<IOptions<LeveeWebOptions>>()?.Value ?? new LeveeWebOptions();
            // The session's clock, so its deadline is read and kept on one.
            var time = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
            // Kestrel waits for open requests as it stops, and a stream never finishes on its own.
            var stopping = httpContext.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(httpContext.RequestAborted, stopping);
            // Opened again after the browser's sign-in changed, it isn't opened as whoever the page wasn't rendered for.
            if (httpContext.Request.Query.TryGetValue(LiveCaller.Key, out var page)
                && LiveCaller.Changed(page.ToString(), LiveCaller.Of(httpContext.User)) is { } changed)
            {
                await TypedResults.ServerSentEvents(new[] { Closing(changed, httpContext)!.Value }.ToAsyncEnumerable()).ExecuteAsync(httpContext);
                return;
            }
            // A push is sent with the session's token as the stream opened, which nothing refreshes while it's open.
            var due = await LeveeSignIn.PushDueAsync(httpContext) ?? DateTimeOffset.MaxValue;
            // A runtime that reads runs resumes from what the browser last held: its own reopening's Last-Event-ID, else the
            // position the runtime put on the URL as it opened the stream anew.
            var capable = httpContext.Request.Query[Resumes] == "1";
            string? after = null;
            if (capable)
            {
                after = httpContext.Request.Headers["Last-Event-ID"] is { Count: 1 } sent
                    ? sent[0]
                    : httpContext.Request.Query.TryGetValue(After, out var held) ? held.ToString() : null;
                if (after == NoPosition || !LeveeClient.Position(after))
                {
                    after = null;
                }
            }
            Result<LeveeSubscription<ResumableEvent<TItem>>> opened;
            try
            {
                opened = await client.ResumeAsync(subscription, after, ended.Token);
            }
            // Answered as the platform answers a stream opening as it stops, rather than thrown into the server's log.
            catch (OperationCanceledException) when (stopping.IsCancellationRequested && !httpContext.RequestAborted.IsCancellationRequested)
            {
                opened = Error.Unavailable(LeveeErrors.Cancelled, "The web is stopping: open the stream again.");
            }
            if (!opened.IsSuccess)
            {
                // Refused as it's opened again (access lost while it was closed), the page is told: a bare status is one the
                // runtime tries again for good, saying nothing.
                if (OpenedBefore(httpContext) && Closing(opened.Error!, httpContext) is { } refused
                    && !(opened.Error!.Kind == ErrorKind.Unauthenticated && await LeveeSignIn.MayBeStaleAsync(httpContext)))
                {
                    await TypedResults.ServerSentEvents(new[] { refused }.ToAsyncEnumerable()).ExecuteAsync(httpContext);
                    return;
                }
                await LeveeResults.Failure(opened.Error!).ExecuteAsync(httpContext);
                return;
            }
            await using var stream = opened.Value;
            // The browser holds a feed up to a position this platform can't resume from (a Host without a key ring, or a handler
            // that reads whole): what it shows can't be brought forward, so the page loads again.
            if (after is not null && !stream.Resumes && each is not null)
            {
                await TypedResults.ServerSentEvents(new[] { new SseItem<string>(NoPosition, Reset) { EventId = NoPosition } }.ToAsyncEnumerable()).ExecuteAsync(httpContext);
                return;
            }
            await TypedResults.ServerSentEvents(Events(stream, httpContext, options, time, due, capable && stream.Resumes ? after ?? NoPosition : null, ended.Token)).ExecuteAsync(httpContext);
        }

        /// <param name="due">
        /// When the session's token is due a refresh the stream can't make (<see cref="LeveeSignInOptions.Recheck"/> after its
        /// last, or near its expiry). Once it has a push to send, nothing is pushed past it, whatever a recheck of the browser's
        /// answered: the stream ends at it, idle or not, and the browser opens it again, its request refreshing the session (or
        /// sent to sign in again) and the page brought up to date. A stream that pushes nothing (signals, a feed) goes on past
        /// it, since what it sends doesn't carry the token.
        /// </param>
        /// <param name="held">
        /// The position the browser holds (<see cref="NoPosition"/> for none) where its runtime reads runs and the platform
        /// resumes this stream, null otherwise: what it sends up to each position goes
        /// as one run carrying the position, what the browser sends back as it opens the stream again, so it's resumed there
        /// rather than brought up to date whole; a reset of a feed loads the page again. Otherwise, a stream opened again is
        /// brought up to date as it follows.
        /// </param>
        private async IAsyncEnumerable<SseItem<string>> Events(LeveeSubscription<ResumableEvent<TItem>> stream, HttpContext http, LeveeWebOptions options,
            TimeProvider time, DateTimeOffset due, string? held, [EnumeratorCancellation] CancellationToken ct)
        {
            var resumable = held is not null;
            // Armed by the first push batched, whether the overload names its events or its callback makes them.
            var pushUntil = DateTimeOffset.MaxValue;
            // Something now, so the status goes out as the stream opens; a browser ignores an event with no data, but keeps its
            // id, which it sends back (Last-Event-ID) as it opens the stream again itself.
            // A resumable stream's id is the position the browser held until a run moves it: a reconnect broken off again
            // before then resumes from it still.
            yield return new SseItem<string>("", "levee:keepalive") { ReconnectionInterval = options.LiveRetry, EventId = held ?? NoPosition };
            // Opened again, what changed while it was closed isn't known, and the URL says what the page first showed, not now.
            var reopened = OpenedBefore(http);
            var showed = reopened ? [] : FirstPaint.Read(http.Request.Query[FirstPaint.Key]);
            var batch = new List<Pending>();
            // The bytes a resumable stream's run holds back for its position, which past MostRun go with none.
            var bytes = 0;
            void Add(Pending pending)
            {
                if (pending.Event.Kind == LiveEventKind.Push)
                {
                    pushUntil = due;
                }
                // A push or a signal pending already is sent once, its last, as the burst would send it: what's held stays one
                // per region however many changes come before it goes. Sent for whatever the page showed if either is.
                var made = pending.Event;
                if (made.Kind != LiveEventKind.Html
                    && batch.FindIndex(p => p.Event.Kind == made.Kind && p.Event.Event.Name == made.Event.Name && p.Event.Fragment.Path == made.Fragment.Path) is >= 0 and var at)
                {
                    batch[at] = pending with { Showed = batch[at].Showed is null ? null : pending.Showed };
                    return;
                }
                bytes += Overhead + Encoding.UTF8.GetByteCount(made.Data ?? "");
                batch.Add(pending);
            }
            var caughtUp = onChange is null;
            var flushAt = time.GetUtcNow();
            // A resumable stream's position read, held until what it follows is sent, as the run's id: null while none is.
            string? position = null;
            // Rendered once the subscription follows, so what commits after is a change it's sent: no window, and a push whose
            // data is what the page showed isn't sent. A resumable stream's first position is where it follows.
            void CatchUp(bool positioned = false)
            {
                // Done before it ever followed (what the page waited on finished as the stream opened), the page is still
                // brought to what is, once.
                if (caughtUp || !(stream.Following || stream.Completed || positioned))
                {
                    return;
                }
                caughtUp = true;
                if (batch.Count == 0)
                {
                    flushAt = time.GetUtcNow() + options.LiveCoalesce;
                }
                foreach (var made in onChange!)
                {
                    Add(new Pending(made, made.Kind == LiveEventKind.Push && showed.TryGetValue(made.Event.Name, out var digest) ? digest : null));
                }
            }
            // The browser's sign-in can change under the credential the stream opened with: asked who it is as it goes. No one
            // signed in sees only what anyone may, so there's nothing to stop showing them.
            var caller = LiveCaller.Of(http.User);
            var recheckAt = caller is null ? DateTimeOffset.MaxValue : time.GetUtcNow() + options.LiveRecheck;
            (string Token, Task<Error?> Answered)? asked = null;
            // Once the browser said it's someone else, that outranks whatever else would be sent or end the stream.
            async Task<SseItem<string>?> CallerChanged() =>
                asked is { Answered.IsCompleted: true } rechecked && await rechecked.Answered is { } someoneElse ? Closing(someoneElse, http) : null;
            // The last event of a subscription that ended without failing: levee/completed once the platform said it's done, which
            // the browser closes the stream on; none when it just stopped, so the browser opens it again. A recheck still asked
            // outranks it: unanswered, the stream is opened again and checked as it opens; answered with someone else, it ends
            // as any caller changed does.
            async Task<SseItem<string>?> Ending()
            {
                if (!stream.Completed)
                {
                    return null;
                }
                if (asked is { Answered.IsCompleted: false })
                {
                    return null;
                }
                return await CallerChanged() ?? new SseItem<string>("completed", LeveeEvents.Completed);
            }
            // Ended here as well as by the request (a recheck unanswered, a caller changed), the read under way stops with it.
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await using var items = stream.GetAsyncEnumerator(reading.Token);
            var next = items.MoveNextAsync().AsTask();
            try
            {
                while (true)
                {
                    // Before anything else is sent, however busy the subscription: a caller changed is never pushed to again,
                    // and a recheck is never put off by items that keep coming.
                    if (asked is { Answered.IsCompleted: true } answered)
                    {
                        asked = null;
                        if (await answered.Answered is { } changed)
                        {
                            yield return Closing(changed, http)!.Value;
                            yield break;
                        }
                    }
                    if (time.GetUtcNow() >= pushUntil)
                    {
                        yield break;
                    }
                    if (time.GetUtcNow() >= recheckAt)
                    {
                        // Unanswered since the last: ended, so the browser opens it again, and its opening checks who it is.
                        if (asked is not null)
                        {
                            yield break;
                        }
                        asked = LiveCaller.Ask(caller!);
                        recheckAt = time.GetUtcNow() + options.LiveRecheck;
                        yield return new SseItem<string>($"{http.Request.PathBase}{LeveeWebPaths.Of(http.RequestServices).LiveRecheck}?token={asked.Value.Token}", LiveCaller.RecheckEvent);
                    }
                    CatchUp();
                    var now = time.GetUtcNow();
                    // A resumable stream's changes wait for the position past them, unless they've grown past a run's bound.
                    var holding = resumable && position is null;
                    var wait = batch.Count > 0 && !holding ? flushAt - now : options.LiveKeepAlive;
                    if (recheckAt - now < wait)
                    {
                        wait = recheckAt - now;
                    }
                    if (pushUntil - now < wait)
                    {
                        wait = pushUntil - now;
                    }
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var timer = Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, time, idle.Token);
                    List<Task> waits = [next, timer];
                    if (!caughtUp)
                    {
                        waits.Add(stream.Followed);
                    }
                    if (asked is { } waiting)
                    {
                        waits.Add(waiting.Answered);
                    }
                    var woke = await Task.WhenAny(waits);
                    if (woke == stream.Followed)
                    {
                        await idle.CancelAsync();
                        continue;
                    }
                    // An answer, or a recheck due, whatever else woke it: the top of the loop takes it first.
                    if (!ct.IsCancellationRequested && (asked is { Answered.IsCompleted: true } || time.GetUtcNow() >= recheckAt))
                    {
                        await idle.CancelAsync();
                        continue;
                    }
                    var ending = false;
                    // A position read with changes in hand: they're sent now, as the run it closes, before anything after it is read.
                    var checkpoint = false;
                    if (woke != next)
                    {
                        if (ct.IsCancellationRequested || time.GetUtcNow() >= pushUntil)
                        {
                            yield break;
                        }
                        if (batch.Count == 0 || holding)
                        {
                            yield return new SseItem<string>("", "levee:keepalive");
                            continue;
                        }
                    }
                    else
                    {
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
                            last = Closing(failed.Error, http);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            yield break;
                        }
                        if (more && items.Current.Kind != ResumableEventKind.Item)
                        {
                            var said = items.Current;
                            next = items.MoveNextAsync().AsTask();
                            if (!resumable)
                            {
                                continue;
                            }
                            switch (said.Kind)
                            {
                                case ResumableEventKind.Resumed:
                                    // The page holds what was sent up to the position: only a region that fetches itself is told once, as
                                    // its own fetch may not have landed.
                                    caughtUp = true;
                                    foreach (var made in onChange ?? [])
                                    {
                                        if (made.Kind == LiveEventKind.Changed)
                                        {
                                            Add(new Pending(made, null));
                                        }
                                    }
                                    // Sent now, at the position the browser holds already: a replay that's caught up may wait long for a change.
                                    if (batch.Count > 0)
                                    {
                                        position = held;
                                        checkpoint = true;
                                    }
                                    break;
                                case ResumableEventKind.Reset when reopened || stream.Following:
                                    // What the page shows can't be brought forward: a feed loads the page again; pushed regions are
                                    // rendered as they are now.
                                    if (onChange is null)
                                    {
                                        yield return new SseItem<string>(NoPosition, Reset) { EventId = NoPosition };
                                        yield break;
                                    }
                                    foreach (var made in onChange)
                                    {
                                        Add(new Pending(made, null));
                                    }
                                    caughtUp = true;
                                    break;
                                case ResumableEventKind.Position:
                                    CatchUp(positioned: true);
                                    position = said.Position ?? NoPosition;
                                    flushAt = time.GetUtcNow();
                                    if (batch.Count == 0)
                                    {
                                        yield return RunOf([], position);
                                        position = null;
                                    }
                                    else
                                    {
                                        checkpoint = true;
                                    }
                                    break;
                            }
                            if (!checkpoint)
                            {
                                continue;
                            }
                        }
                        if (more && !checkpoint)
                        {
                            // What it yields before it follows its changes is what the page shows already, for what a change sends.
                            if (stream.Following || onChange is null)
                            {
                                if (batch.Count == 0)
                                {
                                    flushAt = time.GetUtcNow() + options.LiveCoalesce;
                                }
                                if (onChange is not null)
                                {
                                    foreach (var made in onChange)
                                    {
                                        Add(new Pending(made, null));
                                    }
                                }
                                else
                                {
                                    Add(new Pending(await each!(items.Current.Item, ct), null));
                                }
                            }
                            next = items.MoveNextAsync().AsTask();
                            // Past the bound, what it holds goes now, with no position, however fast the items come.
                            if (!(resumable && bytes > MostRun))
                            {
                                continue;
                            }
                            checkpoint = true;
                        }
                        // What changed before it ended is still sent, unless what ended it was the page's caller refused. A resumable
                        // stream that broke off (not done) drops what no position covers: the browser resumes from the last, and is
                        // sent it again, read as whoever it is then.
                        if (resumable && !checkpoint && !stream.Completed)
                        {
                            batch.Clear();
                        }
                        if (!checkpoint)
                        {
                            CatchUp();
                            if (last is not null || batch.Count == 0)
                            {
                                if ((await CallerChanged() ?? last ?? await Ending()) is { } closed)
                                {
                                    yield return closed;
                                }
                                yield break;
                            }
                            ending = true;
                        }
                    }
                    var (sent, failure, reopen) = await SendAsync(batch, http, time, due, recheckAt, asked?.Answered, ct);
                    batch.Clear();
                    bytes = 0;
                    if (resumable)
                    {
                        // One run, whole or not at all: rendered for whoever is still the browser's caller, and with no push past the
                        // token. Sent with its position, or with none (a run grown past its bound, or the stream's last).
                        if (await CallerChanged() is { } whoever)
                        {
                            yield return whoever;
                            yield break;
                        }
                        if (sent.Any(s => s.Push) && time.GetUtcNow() >= due)
                        {
                            yield break;
                        }
                        if (sent.Count > 0 || position is not null)
                        {
                            var run = RunOf(sent.Select(s => s.Item), reopen || failure is not null || position is null ? NoPosition : position);
                            yield return Encoding.UTF8.GetByteCount(run.Data) > MostRun ? new SseItem<string>(run.Data, Run) { EventId = NoPosition } : run;
                        }
                        position = null;
                        sent = [];
                    }
                    foreach (var (item, push) in sent)
                    {
                        // Answered as the burst rendered, or as the browser took what went before: the rest was rendered for whoever it was.
                        if (await CallerChanged() is { } elsewhere)
                        {
                            yield return elsewhere;
                            yield break;
                        }
                        // Rendered in time, a push can still be held up behind a write the browser is slow to take.
                        if (push && time.GetUtcNow() >= due)
                        {
                            yield break;
                        }
                        yield return item;
                    }
                    if (await CallerChanged() is { } outranks)
                    {
                        yield return outranks;
                        yield break;
                    }
                    if (reopen)
                    {
                        yield break;
                    }
                    if (failure is not null)
                    {
                        if (Closing(failure, http) is { } closing)
                        {
                            yield return closing;
                        }
                        yield break;
                    }
                    if (ending)
                    {
                        if (await Ending() is { } done)
                        {
                            yield return done;
                        }
                        yield break;
                    }
                }
            }
            finally
            {
                if (asked is { } unanswered)
                {
                    LiveCaller.Forget(unanswered.Token);
                }
                // The enumerator isn't disposed under a read still running.
                await reading.CancelAsync();
                try
                {
                    await next;
                }
                catch (Exception e) when (e is OperationCanceledException or OperationFailedException)
                {
                }
            }
        }

        /// <summary>
        /// A burst's events, each signal and push once (its last), each HTML as it came; the pushes rendered as the page's
        /// caller, one whose data is what the page showed left out, unless a change in the same burst sends it. Expired once
        /// a push is due past the session's token (<paramref name="due"/>), or refused as its render crossed it: nothing of the
        /// burst is sent, whatever the render answered, and the stream ends there to be opened again, which brings the page up
        /// to date, rather than closed for good. A push whose render is stale every time ends it the same way, after what
        /// rendered before it, and so does one stale once the browser is due to be asked who it is (<paramref name="recheckAt"/>),
        /// which the stream asks only between bursts. Nothing more is rendered once <paramref name="rechecked"/> says the
        /// browser's caller changed.
        /// </summary>
        private static async Task<(IReadOnlyList<(SseItem<string> Item, bool Push)> Sent, Error? Failure, bool Reopen)> SendAsync(IReadOnlyList<Pending> batch,
            HttpContext http, TimeProvider time, DateTimeOffset due, DateTimeOffset recheckAt, Task<Error?>? rechecked, CancellationToken ct)
        {
            var once = new List<Pending>();
            var at = new Dictionary<(LiveEventKind, string, string?), int>();
            foreach (var pending in batch)
            {
                var made = pending.Event;
                if (made.Kind == LiveEventKind.Html)
                {
                    once.Add(pending);
                    continue;
                }
                var key = (made.Kind, made.Event.Name, made.Fragment.Path);
                if (at.TryGetValue(key, out var index))
                {
                    once[index] = pending with { Showed = once[index].Showed is null ? null : pending.Showed };
                }
                else
                {
                    at[key] = once.Count;
                    once.Add(pending);
                }
            }
            var sent = new List<(SseItem<string>, bool)>(once.Count);
            foreach (var (made, showed) in once)
            {
                if (made.Kind != LiveEventKind.Push)
                {
                    sent.Add((new SseItem<string>(made.Data!, made.Event.Name), false));
                    continue;
                }
                for (var renders = 1; ; renders++)
                {
                    if (time.GetUtcNow() >= due)
                    {
                        return ([], null, true);
                    }
                    if (rechecked is { IsCompleted: true } && await rechecked is not null)
                    {
                        return (sent, null, false);
                    }
                    try
                    {
                        var (html, digest) = await FragmentRenderer.RenderAsync(http, made.Fragment, ct);
                        // Its load may have been sent past it, however late the render began.
                        if (time.GetUtcNow() >= due)
                        {
                            return ([], null, true);
                        }
                        if (showed is null || digest != showed)
                        {
                            sent.Add((new SseItem<string>(html, made.Event.Name), true));
                        }
                        break;
                    }
                    catch (FragmentFailedException failed)
                    {
                        // Past it, the failure may be the stale token's, and nothing of the burst goes out with it.
                        if (time.GetUtcNow() >= due)
                        {
                            return ([], null, true);
                        }
                        // A write committed under the render: rendered again while the push is still in hand, since an item's
                        // push has no catch-up to make it again. Stale every time, the stream ends for the browser to open
                        // again, which LiveRetry paces.
                        if (failed.Error.Code == LeveeErrors.Stale)
                        {
                            if (renders < StaleRenders && time.GetUtcNow() < recheckAt)
                            {
                                continue;
                            }
                            return (sent, null, true);
                        }
                        return (sent, failed.Error, false);
                    }
                }
            }
            return (sent, null, false);
        }

        /// <summary>A resumable stream's events up to <paramref name="position"/>, as one event whose id it is.</summary>
        private static SseItem<string> RunOf(IEnumerable<SseItem<string>> events, string position) =>
            new(JsonSerializer.Serialize(events.Select(e => new RunEvent(e.EventType, e.Data)), RunJson), Run) { EventId = position };

        // An SSE data line, never HTML: only what JSON itself needs is escaped, so a run's size is its HTML's.
        private static readonly JsonSerializerOptions RunJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private sealed record RunEvent([property: System.Text.Json.Serialization.JsonPropertyName("event")] string Event,
            [property: System.Text.Json.Serialization.JsonPropertyName("data")] string Data);

        /// <summary>How many times a push refused <c>store.stale</c> is rendered before the stream ends to be opened again.</summary>
        private const int StaleRenders = 3;

        /// <summary>An event to send; for a push sent as the stream catches up, the digest of what the page showed, which it isn't sent again for.</summary>
        private readonly record struct Pending(LiveEvent Event, string? Showed);

        /// <summary>Whether this page opened its stream before: the browser reopening it, or the runtime opening it anew.</summary>
        private static bool OpenedBefore(HttpContext http) => http.Request.Headers.ContainsKey("Last-Event-ID") || http.Request.Query.ContainsKey(Reopened);

        /// <summary>A failure's last event: none for one that may pass, so the browser opens the stream again; <c>levee:closed</c> for one that won't.</summary>
        private static SseItem<string>? Closing(Error error, HttpContext http) =>
            error.Transient
                ? null
                : new(JsonSerializer.Serialize(ProblemView.From(error, System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier), LeveeJson.Options),
                    LeveeEvents.Closed);
    }
}
