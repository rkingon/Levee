---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# htmx's wiring written as strings in a web's markup

Built: what htmx fetches is a fragment, a component marked `[Fragment("/{tenant}/notes/list")]` that `MapLeveeWeb` maps
(its route's values bound to the `[Parameter]`s of their names, a post's form fields to its others) and the build writes
a typed URL for (`NoteList.For(tenant)`). Three components take that URL and write the rest: `HxRegion` fetches into
itself (`morph:innerHTML`, on load and on its live page's event), `HxForm` posts and is replaced by the answer, a 422 as a
success, and `HxButton` sends one thing and morphs its region. LEVEE035 refuses `hx-get`, `hx-post`, `hx-put`,
`hx-patch`, `hx-delete`, `hx-target`, `hx-trigger`, `hx-select` and `hx-swap` written by hand, but `hx-target="this"`,
`hx-target="closest x-tag"` naming an element of the web's, and, beside `sse-swap`, a swap that keeps the element; and a
fragment's route the URL can't be written for, or a value with no `[Parameter]` a route carries. A fragment gets its
data through the `LeveeClient` before it renders ([`Fragment<TData>`'s `LoadAsync`](web-fragments-load-first.md)), and
fails as `.OrFail()` does, answered as `LeveeResults.Failure(error)`.

**Why:** a trial's bugs came from the strings, not from htmx: an `hx-swap="morph"` on the element that fetched morphed it
into the fragment, which has no `hx-get`, so the list stopped refreshing; and focus after a 422 went to the body, because
the runtime looked for the invalid field in the swap's target, the old form `outerHTML` had already taken away. The
first can't be written now (a region only morphs its children, and a swap by hand doesn't build); the second is fixed in
the runtime, which reads the element htmx settled, the new form. A source generator can't see Razor's output, so the
URL is written from the markup (its `@attribute`, its `@code` block's `[Parameter]`s and the usings they're typed
under, its namespace as Razor makes it) or a code-behind's symbols, and the analyzer holds it over the compiled
component, so a parameter the build couldn't read is said, never silently a URL with no `For`. `sse-connect` and
`sse-swap` were the markup's own until [the stream pushed fragments](web-fragments-pushed-over-the-stream.md), whose
components write them; a trigger of an element's own is `htmx.ajax`
with the URL the server rendered (`data-url="@NotePreview.For(...)"`), since a trigger string is the next thing to type.
