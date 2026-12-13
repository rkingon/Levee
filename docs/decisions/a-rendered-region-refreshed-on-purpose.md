---
status: built
release: 0.14.0
from: the maintainer
---

# A rendered region refreshed on purpose

Built: every `HxRegion` but a pushed one fetches itself again on Levee's own event, `levee:refresh`, and only the nearest
does (`hx-trigger="levee:refresh consume"`, beside its `load` or stream signal). A plain region whose first paint is its
fragment (`Rendered="true"`), which [had no `hx-get`](a-region-rendered-with-its-page.md), now carries one with that as
its one trigger, so a click inside still fetches nothing.
A write's answer names the regions it changed, `Http.Response.RefreshRegion(NoteActivity.For(Tenant))`, and every region
on the page showing that URL refreshes, whatever the answer swaps and even if its requester is gone; the page fires it
with `htmx.trigger(element, 'levee:refresh')` on the region or inside it. A region whose requests overlapped a write into
it (a refresh in flight as a button inside posts, two buttons' answers) fetches itself once more after the last write
ends ([A region refreshed on purpose](../web.md#a-region-refreshed-on-purpose)).

**Why:** a server-rendered region is one that changes; one only a button inside can refresh can't follow what changed
elsewhere on the page. A pushed region is left to its stream, since a fetch could land after a newer push; and answers
that overlap a write can land in any order, so the region is read once more after it rather than trusting the last to
arrive.
