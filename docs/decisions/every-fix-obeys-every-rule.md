---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# A rule's `Fix:` that shows a shape another rule refuses

Built: every `Fix:` is held to the rules. LEVEE025's fix for `[StreamRendering]` named a hand-written region,
`<section hx-get="/fragment" hx-trigger="load">`, which LEVEE035 refuses. It now names the typed shape: an
`<HxRegion Get="@SalesReport.For(Team)">` around what the page says meanwhile, its fragment loading first
(`Fragment<TData>`). LEVEE025's right shape in [the rules](../rules.md) says the same. `MessageTests` scans every rule's
`Fix:`, the Vite plugin's messages (`rules.json`), every brief `Levee.Web` gives `dotnet levee brief`, and every right
shape in `docs/rules.md`. It fails on a shape a rule refuses, naming that rule. It checks the scan against a set of
known wrong shapes, so it can't pass by finding nothing.

**Why:** a trial followed LEVEE025's fix, the next build refused what it wrote, and the developer stopped trusting the
fixes after it. A message is the instructions, so one that is wrong costs more than the one build. Reviewing each
message by hand is how the fix went wrong in the first place: it was written before LEVEE035 existed. So the check is a
test. It matches shapes as they'd be written (`hx-get="`, `fetch(`, `document.addEventListener(` without its signal).
It doesn't match a shape named only to say it's not (no `@rendermode`), or one a rule allows (`hx-target="this"`).
