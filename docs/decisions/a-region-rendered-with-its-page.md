---
status: built
release: 0.13.1
from: a consumer
---

# A plain region whose first paint is already its fragment, fetched again on load

Built: `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />` renders `Get`'s component itself, given the values its
`For` was given, inside the page's request and as its caller, as the region's first paint; it writes no `load` trigger.
It stays the region: its marker and its morph, so an `HxButton` inside still answers into it. A plain one writes no
`hx-get` either, since htmx fetches a `<div>` with no trigger on a click, which bubbles from every button inside. With
`Push` it's the pushed region's first paint, its digest on the stream's URL as given content's is; with `Live`, the signalled
one's. Content beside it would never show, so the region refuses it as it renders, and the build refuses it in markup
([LEVEE179](../rules.md#levee179-a-rendered-region-is-its-fragment-alone)).

**Why:** a region's content is a placeholder or, on a live region, what the page already has, and a spinner and the real
fragment look the same to the region, so Levee can't tell a plain region whose content is already current; making that
the default would fetch nothing for every region whose content is a placeholder. Rendering the fragment from `Get` rather
than trusting content keeps the page from writing it twice, and makes the first paint what the region's fetch would
answer: the same component and values, the same load, the same caller, a failure answered as the endpoint's would be.
