# Developing locally

<!-- guide: stub -->

## Levee decides

Under `dotnet levee dev`, everything outside the app's own processes and its database is a stand-in by default: a
vendor's delivery is captured, an identity provider is Levee's own, and mail, SMS, push and webhooks land in an inbox
the CLI and a browser read, each provider or scheme let through to the real service only where the app says so.
Postgres is always real, since row-level security, grants and transactions are what Levee holds and a mocked database
would hide them ([the decision](decisions/local-development-stands-in-for-what-the-app-doesnt-own.md)).

## You write

Nothing, to start: `dotnet levee dev` runs every Host and web of the app, and each Host it runs in Development sends the
checkout's collector what each call did. The rest is To be written.

## The collector

`dotnet levee dev` runs one collector per checkout, on 127.0.0.1 at a port the system picks, with a token new each run.
It hands each Host it runs in Development the collector's URL and the token (`LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`),
and removes both from every other process it starts. A Host given them sends a record of each call and each captured
delivery, without waiting: a record the queue has no room for, or the collector never takes, is dropped. The collector
keeps the last 1000 of each, and every route it serves takes the run's token, reads included.

```sh
dotnet levee dev              # the Hosts, the webs, the database and the collector
dotnet levee dev trace        # what the Hosts did, newest first
dotnet levee dev inbox        # what they'd have sent
dotnet levee dev ui           # the collector in a browser
```

A second `dotnet levee dev` in the same checkout (one Host in another terminal) joins the collector the first runs, and
its Hosts' records go there until the first stops. The CLI finds it through `.levee/dev-collector.json`, which only
its user can read.

## Trace

To be written.

## Inbox

To be written.

## Diagram

To be written.

## UI

`dotnet levee dev ui` opens the collector in a browser at its own origin, `<checkout>.collector.localhost`, which
browsers resolve to this machine: its one session cookie never sits beside the app's, nor another checkout's. The URL it
opens is good once, for a minute. The rest is To be written.

## Sign in

To be written.

## Jobs

The collector reads the checkout's queue from the database dev made, as the jobs role, through Oxbow's own client: the
jobs waiting, running, failed (another attempt coming) and dead (out of attempts, or ended for good), one job's
attempts, and a retry.

```sh
dotnet levee dev jobs              # newest first, all but the completed
dotnet levee dev jobs --failed     # failed and dead
dotnet levee dev jobs --stuck      # running, with no sign of their run for two minutes
dotnet levee dev jobs 42           # its attempts, and the call that enqueued it
dotnet levee dev jobs retry 42     # run it again now
```

A job's operation is named where its input isn't sealed. Each failed attempt says how it ended (it threw, timed out,
was cancelled or rescued), what it threw by type, and Levee's own code; never the message, which is whatever the handler
wrote and stays in the Worker's log, nor the job's input. An app's own refusal code is the attempt's call's: the job names
the call that enqueued it, and `dotnet levee dev trace` shows that call and each attempt linked to it.

Stuck is a suspicion, not a verdict: Oxbow keeps no record of which process holds a run, so a running job is shown stuck
once neither its attempt starting nor a heartbeat has been seen for two minutes. A retry is Oxbow's own: a job that isn't
running is made available now (one out of attempts gets one more; a completed one runs again, its operation answering as
it recorded); a running one is refused, since Oxbow's retry leaves it alone and its rescuer is what takes back a stuck
one, once it's been quiet past `RescueStuckJobsAfter`. The routes are the collector's (`GET /jobs?state=`,
`GET /jobs/{id}`, `POST /jobs/{id}/retry`), behind the run's token, a browser's retry behind the collector's origin and
its session's antiforgery header ([the decision](decisions/dev-reads-the-queue-and-retries-a-job.md)).

## Origins and cookies

Each web is reached at `localhost` by default, as the redirect URIs an identity provider registers for development
name it. `dotnet levee dev --named-origins` reaches each web at its own name instead (`http://site.localhost:<port>`), so
two webs' cookies, or two apps', never pile onto one `localhost`; its https URL stays on `localhost`, the one host the
development certificate names. A web's host forwards no cookie to its Vite, which reads none, so a large sign-in
cookie never makes Vite refuse a module.

## What holds it

A Host handed the collector outside Development refuses to start, and so does one handed only half of it, or a
collector that isn't http on a loopback address. Nothing for an app to register: the Host's unit of work
(`AddLeveePostgres`) turns it on, only where `dotnet levee dev` hands it the collector, so a Host built and deployed as it
always is has none. The collector is the tool's own process, never a Host's. A browser's change through it needs the
collector's own origin and its session's antiforgery header.

## Your choice

To be written.

## Not here

None yet.
