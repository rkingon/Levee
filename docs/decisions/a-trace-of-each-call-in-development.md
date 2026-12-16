---
status: built
release: 0.16.0
from: the maintainer
---

# A trace of each call in development

Built: a Host under `dotnet levee dev` sends the checkout's collector a record of each call, read back with `dotnet levee dev trace` ([trace](../dev.md#trace)). Each dispatched operation, each attempt of a job, a process or an inbound delivery is one call with an id of its own, a retry a new one; a job's attempt is linked to the call that enqueued it, whose id the job's row keeps in its metadata (`levee:call`, never its args, which a sealed job encrypts), and never made its child. A record holds who called, each step against its start, the SQL read from Npgsql's own spans with every literal stripped (or its text left out where a lexer can't be sure), what was enqueued and how it ended: a refusal's code and who refused it, a bug that was one of Levee's checks named with its declared `Fix:`. Never the call's input, a failure's own message, or a literal. Nothing for an app to write, and nothing captured in a Host without the collector ([the collector](a-dev-collector-beside-the-apps-processes.md), one stand-in of [what the app doesn't own](local-development-stands-in-for-what-the-app-doesnt-own.md)). Under dev, Npgsql's span for each command exists because Levee asked for it, so an exporter of the app's that listens to Npgsql is told of it too, raw text included; Levee never asks for it to be recorded. An attempt's record runs from its worker's first look at it to what it tells the queue, the call a job's attempt dispatches recorded into it. An event a drain delivers to the app's sink is no call: it isn't dispatched, and what it leads to (a job, an operation) is traced as that call. A discard settled later from Levee's own job-end row isn't linked: that row keeps no enqueuer, and a column for it would cost every app an owner's upgrade. Not over MCP: the collector is the tool's process, not a Host's catalog.

**Why:** "why was this refused, what did it run, which request queued this job" is what a developer or an agent asks first, and the answer should be one command that holds no customer's data, not a log to grep or an exporter to set up.
