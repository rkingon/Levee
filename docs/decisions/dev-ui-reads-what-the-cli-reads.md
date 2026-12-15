---
status: open
release: next
from: the maintainer
---

# The dev collector in a browser: traces, inbox, jobs, the model, sign-in and a playground

Open, slotted into [0.16.0](../roadmap.md#0160): `dotnet levee dev ui` opens a page the collector serves from the tool itself ([the UI](../dev.md#ui)), reading the routes the CLI reads and nothing else: the calls and one call whole, the inbox, the queue and a retry, one running Host's model and its diagrams (Mermaid compiled into the tool, so nothing comes from a CDN), a web's sign-in opened in that browser, and a playground that runs an operation on a Host through its own operations' route (`/ops`, or the path it moved them to, named beside it once and kept), its authentication and its principal's delegate, as the claims given (a Development token) or, on Levee.Identity, a token the Host issued. The page runs only the tool's scripts and every value is shown as text; a delivery's HTML is served apart, sandboxed by its own policy, in a frame only the page may hold; a code shows only when asked for, and only its own. The playground's call goes from the collector, never the browser, to a Host dev runs in Development on this machine, once that Host has proved at that path, asked by a method of its own (`LEVEE-DEV-HELLO`) so the proof takes no path of the app's, on the connection the call then rides, that it holds the run's token: a Host composes that proof with its operations, only where dev handed it the collector. A call whose answer never comes is said to have maybe run, and isn't sent again. The outbox and a queue's depth wait for a route that serves them, and choosing who signs in from the page waits for an arm held to one browser's challenge rather than a web's client. Not over MCP, as [the collector](a-dev-collector-beside-the-apps-processes.md) isn't; one stand-in for what the app doesn't own ([the decision](local-development-stands-in-for-what-the-app-doesnt-own.md)).

**Why:** what an agent reads at a terminal a person wants to see at a glance; the page is the CLI's routes drawn, so neither knows anything the other doesn't, and a call made from it goes through the app's own pipeline as any client's would.
