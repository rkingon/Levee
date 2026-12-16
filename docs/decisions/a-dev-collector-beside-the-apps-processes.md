---
status: built
release: 0.16.0
from: the maintainer
---

# A dev collector beside the app's processes

Built: `dotnet levee dev` runs a collector for the checkout, on 127.0.0.1 with a token new each run, and hands each Host it runs in Development its URL and a credential of the Host's own, made from the token, which reaches only what a Host sends; the Host sends it what each call did and each delivery it captured, and the CLI and a browser read it back ([the collector](../dev.md#the-collector)). Nothing for an app to write: the Host's unit of work turns its side on, only where dev hands it the collector, and a Host handed one outside Development refuses to start. The records' shapes are one file compiled into the Host's package and the tool, not a package of their own, since a reference can't be limited to Development and a package would ship in every production build. A browser reaches the collector at its checkout's own origin (`<checkout>.collector.localhost`), and a web reaches its own name under `localhost` with `--named-origins`, off by default since a provider's registered development redirect names `localhost` (one stand-in for what the app doesn't own, [the decision](local-development-stands-in-for-what-the-app-doesnt-own.md)). Not over MCP: Levee.Mcp is a projection of a Host's catalog, filtered by its caller, and the collector is the tool's process, not a Host's.

**Why:** what an app did in development (a call refused and the rule why, a code it sent, the SQL it ran) is read most by an agent at a terminal, so it's one place the CLI reads, kept by the process that started the Hosts, never by a Host that could be deployed with it.
