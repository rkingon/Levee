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

**Why:** a signal cost each change a second round trip, and a page opening a subscription that reads all, then follows,
fetched its region once per item it opened with: a burst for nothing, since the page had just rendered them. The stream
already runs as the page's caller (its request's `HttpContext`, its credentials forwarded by the `LeveeClient`), so the
fragment it renders is the one the region would have fetched, through the same operation, authorized the same way. The
opening read's end is the platform's to say, not a timer's: only the handler knows where its read of what is ends, so the
dispatcher marks it where the handler first reads the signals it watches (or before its first item, when it watches
none), and the HTTP projection sends it as `following`, which a reader that doesn't know it skips. Opened again after a
failure that may pass (`Last-Event-ID`, or `levee-reopened` on a stream htmx opens anew), the page is brought up to date
once, since what changed meanwhile isn't known. What commits between the page's render and its stream's opening shows
with the next change: closing that window would take the page telling the stream what it rendered, which no fragment
says yet.
