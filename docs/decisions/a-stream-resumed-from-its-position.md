---
status: built
release: next
from: the 0.17.2 trial
---

# A stream resumed from its position

Built: a subscription whose handler is an `IResumableSubscriptionHandler` hands its reader a position after what it read:
the handler's own text (a feed's cursor, with what the reader's view depends on), sealed under the Host's key ring,
bound to the stream's name, its caller (subject, delegate client, credential words, holder), scope, the caller's roles
there and its input, and held for `LeveeOptions.SubscriptionResume`. Opened again with it (`Last-Event-ID`) on any
replica, the stream says `resumed` and sends what changed since; a position that doesn't hold, or that the handler no
longer keeps (`ResumeAsync` answering null, or `Resumable.Reset` in a replay), says `reset` and sends what is. What is
and its position come from one read-only operation, and a reader that breaks off before the first position holds none.
A resumable stream whose caller now reads as another role ends at its recheck (`stream.view_changed`). `LeveeClient.
ResumeAsync` reads it in order; a live page whose runtime says it can (`levee-resumes`) sends each run up to a position
as one `levee/run` event carrying it, so the browser holds all of a run or none, resumes on reconnecting, and loads the
page again on a feed's reset. Every other handler reads what is as it opens, as before.

**Why:** a reopening reader re-read what is, so a feed appended its opening items again and a client of its own couldn't
tell what it missed while closed. Postgres notifications are invalidations, never kept: only a source the app keeps in
order can say what changed since.

Not taken:
- **A log of every signal, kept by Levee:** a write per signal, retention, and still not the data; the app's feed is the
  durable, ordered source, and never skips a row that commits late.
- **A counter per connection:** another replica can't continue it, and it says nothing of what committed meanwhile.
- **`FeedCursor` as the position's type:** another kept source (a vendor's event log) has a cursor of its own; the
  handler's text, bounded, is enough.
- **Dropping a feed's duplicates by element id:** an element's id names an element, not a delivery; a run is delivered
  whole instead.
