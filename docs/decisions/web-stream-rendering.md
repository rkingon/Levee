---
status: held
release: 0.0.1-alpha.6
from: the maintainer
---

# A page that waits on the platform, streamed with `[StreamRendering]`

Held: a page is sent at once, and what it shows that waits on the platform is a region that asks for itself once the
page is shown (`<HxRegion Get="@SalesReport.For(Team)">`, a fragment that [loads it before it
renders](web-fragments-load-first.md)), saying so until it's answered. `[StreamRendering]` in a web fails its build
(LEVEE025).

**Why:** a streamed page sends what it rendered before its first await, and the rest after `</html>`, as `<blazor-ssr>`
templates only Blazor's script applies; a Levee web loads no Blazor script, so the page would show its placeholder for
good, and a boosted navigation, which htmx reads whole, gets the same. Applying the templates ourselves would make
Levee's runtime own a format Blazor keeps private. A region that loads itself does the same work in the shape a web
already has: the page paints at once, the fragment is rendered whole (a fragment's renderer waits for every await), and
htmx swaps it in.
