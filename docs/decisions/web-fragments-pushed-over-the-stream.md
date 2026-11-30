---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# A live region that fetches itself again on every signal, and once per item as its page opens

Built: a live page's stream renders a region's fragment itself, on the server, as the page's caller, each time the
subscription says something changed, and sends it as the event's HTML: `LiveEvent.Push(NoteEvents.Changed,
NoteList.For(tenant))` on the stream, `<HxRegion Get="@NoteList.For(Tenant)" Push="@NoteEvents.Changed">` on the page,
which morphs it in with no request of its own. Changes within `LeveeWebOptions.LiveCoalesce` (20 ms) are one push. What
the subscription yields as it opens is skipped, up to the platform's new `following` event: the page rendered it. A
signal the region fetches again on (`LiveEvent.Changed`, `Live="@..."`) stays, for a region whose fragment depends on what
the reader changed after the page loaded (a filter, a page of results), which the stream, holding the URL the page
opened it with, can't render. Push is the docs' and the sample's live list.

The page is current from the moment its stream opens. A pushed region's first paint tells its `<HxLive>` a digest of
the data its fragment loaded (the wire's JSON of `Fragment<TData>.Data`, hashed), which writes it on the stream's URL
(`levee-seen=notes:<digest>`); once the subscription follows, the stream renders each pushed fragment as the page's
caller and sends it only if its digest isn't the page's. A pushed region with no content isn't fetched on load: the
stream's push as it follows is its first paint. A signal is sent once as it follows. Opened again after a failure, the
stream brings the page up to date once it follows, not before it watches.

**Why:** a signal cost each change a second round trip, and a page opening a subscription that reads all, then follows,
fetched its region once per item it opened with: a burst for nothing, since the page had just rendered them. The stream
already runs as the page's caller (its request's `HttpContext`, its credentials forwarded by the `LeveeClient`), so the
fragment it renders is the one the region would have fetched, through the same operation, authorized the same way. The
opening read's end is the platform's to say, not a timer's: only the handler knows where its read of what is ends, so the
dispatcher marks it where the handler first reads the signals it watches (or before its first item, when it watches
none), and the HTTP projection sends it as `following`, which a reader that doesn't know it skips. Opened again after a
failure that may pass (`Last-Event-ID`, or `levee-reopened` on a stream htmx opens anew), the page is brought up to date
once, since what changed meanwhile isn't known.

**Why the first paint says what it loaded:** a write that committed after the page rendered and before the stream's
subscription watched stayed invisible until another write (a trial reproduced it in Chromium and WebKit, and the
generated tests passed over it). Only a read after the watch is current, and only the page knows what it showed. Levee
has no change position it could read for a page cheaply: a signal is a notification, never kept, and a per-scope counter
would be a write on every signal and a row every writer contends on. The data the fragment loaded is what the page
showed, and the same load as the same caller makes the same digest on the stream, whatever the render around it, so
comparing digests is exact and costs one read per open, no push when nothing changed. A digest of the HTML would need
the page's render of the region, which Blazor doesn't hand a component; a push on every open would swap every page
once for nothing. A region fetched on load beside the stream could answer with a read older than the stream's push and
overwrite it, so a pushed region with no content is filled by the stream instead: one render, as the fetch was. A
region that follows a signal fetches what the stream can't render, so it's signalled once as the stream opens, a fetch
per open; a push is the shape for a list that's the page's for as long as it's open.
