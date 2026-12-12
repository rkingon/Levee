---
bump: minor
---

## Upgrading
- **Every `HxRegion` but a pushed one writes `levee:refresh consume` into its `hx-trigger`**, and a plain
  `Rendered="true"` region now writes `hx-get` with that as its one trigger (a click inside still fetches nothing). A
  test asserting a region's exact markup changes with it.

## Levee.Web
- **A region refreshed on purpose ([decision](docs/decisions/a-rendered-region-refreshed-on-purpose.md)):** a write's
  answer names the regions it changed, `Http.Response.RefreshRegion(NoteActivity.For(Tenant))`, each refreshed wherever
  the page shows it, a 204's answer and a requester gone included; the page fires `htmx.trigger(element, 'levee:refresh')`
  on a region or inside it, and the nearest region refreshes. A pushed region is left to its stream.
- **A region whose requests overlapped a write into it is read once more** after the last write ends, so a refresh in
  flight as a button posts, or two buttons' answers crossing, leave it as the platform is now.

## Docs
- **[Web](docs/web.md#a-region-refreshed-on-purpose):** a region refreshed on purpose, from a write's answer and from the page.
