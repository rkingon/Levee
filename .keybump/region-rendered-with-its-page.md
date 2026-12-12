---
bump: patch
---

## Upgrading
- **A region adopting `Rendered="true"` loses its content, refused otherwise (LEVEE179):** remove the placeholder or the
  child component between its tags, `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />`. A region keeping its placeholder omits
  `Rendered`.

## Levee.Web
- **[A region whose first paint is its fragment, rendered with the page](docs/web.md#what-a-region-shows-first):**
  `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />` renders `Get`'s component itself, with the values its `For`
  was given, inside the page's request and as its caller, and never fetches it as it's shown: no `load` trigger, and on a
  plain region no `hx-get` (an `HxButton` inside still morphs it). With `Push` or `Live` it's that live region's first
  paint, the fragment no longer written twice. Given content too, it refuses to render. Regions written as before are
  unchanged. See [the decision](docs/decisions/a-region-rendered-with-its-page.md).

## Levee.Cli
- **`dotnet levee generate live` writes its page's region rendered with the page:** `<HxRegion ... Push="..." Rendered="true" />`,
  in place of the list component written again as its content.

## Levee.Analyzers
- **[LEVEE179](docs/rules.md#levee179-a-rendered-region-is-its-fragment-alone): a rendered region given content is
  refused at build.** `<HxRegion ... Rendered="true">` with content between its tags, which it would never show.
