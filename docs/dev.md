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

Each call a Host makes under `dotnet levee dev` is one record: an operation or query, each attempt of a job or a process,
and each attempt of an inbound delivery. It has an id of its own, and a retry gets a new one. A job's attempt is linked to
the call that enqueued it, never made its child: the enqueuer's id is kept in the job's row, so every attempt, a retry's
included, says which call it came from. An operation a handler sends is a call of its own too.

```sh
dotnet levee dev trace                          # the last 50, newest first
dotnet levee dev trace --refused                # only those that didn't end ok
dotnet levee dev trace --operation notes.create --last 5
dotnet levee dev trace 0190a3c4d5e6f708192a3b4c5d6e7f80   # one call whole
dotnet levee dev trace --json                   # the records as the collector serves them
```

A line says when, the call's id, how it ended (`ok`, `refused`, `failed`), how long it took, what it was, how it came
(`http`, `mcp`, `job`, `process`, `inbound`, `operation` for one a handler sent) and who called. Beneath a refusal are its
code and who refused it (`access policy Acme.Policy`, `credential limits`, `admission Acme.OnePlan`); beneath a bug that was
one of Levee's own checks, the check and its `Fix:`. One call shows each step against its start (scope, authorize,
admission, handler, audit, enqueue, provider, commit, rollback), its SQL, what it enqueued, and the attempts of the jobs it
enqueued.

What a record never holds: the call's input or result, a failure's own message (only its code: a handler's or a policy's
words, or the JSON reader's about the input, can carry what the caller sent), or a literal of its SQL. Each statement is
read from Npgsql's own spans, EF's and Levee's alike, and kept with every literal a `?` and every comment gone; a command
Levee can't strip safely (a `SET`, DDL, a type modifier that isn't a number, a quote it can't be sure where Postgres ends)
keeps its time and loses its text. A bug's message is Levee's own, with the trace to quote.

Nothing is captured in a Host without the collector: the dispatcher checks for a sink once, and nothing is timed,
formatted or listened for without one. While a Host under dev runs a call, Npgsql's span for each command exists because
Levee asked for it, so an exporter of the app's that listens to Npgsql is told of it too ([the decision](decisions/a-trace-of-each-call-in-development.md)).
A subscription's record is its opening.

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

To be written.

## Providers

Each provider is answered as it declares ([in development](providers.md#in-development)): its stand-in by default, else
its vendor's sandbox, a local emulator, the vendor itself (said why), off or dropped. A run changes that without code:

```sh
dotnet levee dev --off acme                     # every acme action fails as the vendor down: the outage drill
dotnet levee dev --real zip_lookup              # the vendor itself, with the development credential its settings give
dotnet levee dev --record zip_lookup            # through to the vendor once per request, each answer kept
dotnet levee dev --scenario acme=rate_limited   # the stand-in [StandIn(typeof(AcmeApi), Scenario = "rate_limited")] names
```

Each flag repeats, one way per provider; a provider no Host the run starts in Development declares refuses the run. The
choices go to each Host dev runs in Development as `LEVEE_DEV_PROVIDERS`, never to a web, and are refused in a launch
profile; a Host handed them outside Development refuses to start, as does one handed a scenario its provider doesn't
declare.

`--record` keeps each answer in the checkout's `.levee/recordings`, which git ignores, one file per request (its method,
its path and query without credentials, its body without credential-like fields, its connection and its key): a request
answered once is replayed, never sent again, and two Hosts recording into the checkout send it once. Only an answer the
action reads as a record Levee knows is kept, as that record with its `[Secret]` and `[Personal]` members and anything
named like a credential replaced; one read by its own read, a stream, or a record holding JSON it doesn't model
(`JsonElement`, extension data) is passed through and not kept, the log saying why. No request header is ever kept. A
stand-in's `Vendor.Recorded()` replays what was kept on any later run; nothing kept for the request is refused, saying
to record it.

A dropped provider's sends are logged as `dropped in Development` with what each would have sent: its method, its path
with credentials left out, and the record it carried with its secrets replaced.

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
