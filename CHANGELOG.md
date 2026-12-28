# Changelog

## 0.27.0 (2026-12-28)

Work starts when it's committed, and a webhook that isn't yours costs nothing to keep. A product-event drain can run as
soon as a matching write commits (`DrainOptions.WakeOnCommit`), its schedule staying as the backstop; a job no longer
waits for its queue's poll, whether an operation, a vendor's delivery, a poll, a socket or a staff retry made it ready;
and a source can decline a verified webhook before its row and its job are written (`IInboundFilter<TRecord>`). A
vendor's DELETE can carry a body (`ProviderRequest.Delete(path, body)`), and an action done once can be its SDK's call, for a
vendor that takes no idempotency key (Amazon SES). An app with jobs applies Oxbow 1.3's migration
before this release's grants: see Upgrading.

**Upgrading:**

- **A DELETE declared `Acts.Reads` no longer builds (LEVEE023):** declare it `Acts.Idempotently` where a repeat lands the same
  state (a delete by id), otherwise `Acts.ByKey` or `Acts.Once`, and send it from an operation declaring `Effects.External`.
- **Oxbow 1.3.0, and its schema version 4, applied before the modules and the grants:** Levee inserts, cancels and retries a
  job through the functions version 4 adds (`oxbow_job_insert`, `oxbow_job_cancel`, `oxbow_job_retry`) and writes Oxbow's
  queue by hand no more. An app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` in its own
  `Directory.Packages.props` pins 1.3.0, which `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. In order:
  1. The tool and the packages to 0.27.0.
  2. Oxbow's version 4. A Tool that runs `LeveeJobsSchema.Create()` every deploy (the scaffold's,
     [the Tool, whole](docs/postgres.md#the-tool-whole)) applies it itself, nothing to add. An app whose own migrations
     install Oxbow's tables adds a migration, `migrationBuilder.Sql(LeveeJobsSchema.Create())`, which applies Oxbow's
     migrations past the version installed; not a range of `OxbowSchema.GetMigrations`, which fails on a fresh database an
     earlier migration already took to version 4. A queue at another table prefix runs, once, against each database at version 3, the SQL of
     `OxbowSchema.GetMigrations(3, 4, "public", "<prefix>")`: a repair as the owner, never a migration a fresh database replays.
  3. The Tool's modules and grants, as every deploy (`LeveeSchema.Modules`, `LeveeSchema.Grants`, `LeveeJobsSchema.Grants`).
  4. The Hosts.

  Version 4 adds three functions and changes no table, and Oxbow 1.2 runs on it, so 0.26 Hosts keep working beside 0.27's
  through the rollout; `LeveeJobsSchema.Create()` also runs Levee's guard again, as it does every deploy. Without version
  4, the inbound module's install, `LeveeJobsSchema.Grants` (and `dotnet levee db grants --jobs-role`), a Host's start,
  `dotnet levee dev` and `LeveePostgres.StartAsync` each refuse, naming step 2, and the deploy commits nothing, so 0.26's
  functions stay as they were ([From 0.26 to 0.27](docs/deploying.md#from-026-to-027)).

### Levee
- **`IInboundFilter<TRecord>`, on a webhook's source beside `IInboundSource<TRecord>`:** `KeepsAsync(record, arrival, ct)`
  is asked once a delivery verifies and before anything of it is kept; false is answered 2xx and keeps no row, no dedupe
  marker and no job, counted `declined` on `levee.inbound.deliveries`. Its one lookup is `arrival.ReadAsync(read, ct)`, a
  read sent as the connection, and nothing the filter runs writes, enqueues, opens a stream, reaches a vendor (a billed read
  included) or reports usage. A timeout (`InboundOptions.FilterTimeout`, a second by default), a throw, a failed or
  unfinished read, an unreadable body, or more than 16 of a source's filters and reads at once keep the delivery, counted on
  `levee.inbound.unfiltered` by `levee.inbound.reason` ([guide](docs/inbound.md#declined-before-its-kept),
  [decision](docs/decisions/a-source-declines-a-verified-webhook-before-its-kept.md)).
- **`LeveeErrors.InboundFilterBusy` (`inbound.filter_busy`):** a filter's read past its source's bound.
- **`dotnet levee brief` gives a product-event drain its `d.Login`:** its shape still set `d.DataSource`, whose role the
  Tool doesn't grant, so an app written from it didn't start ([Product events](docs/events.md)).

### Levee.Cli
- **`dotnet levee dev inbound` says when a source's filter declined the replay:** nothing was kept.

### Levee.Events
- **`DrainOptions.WakeOnCommit`:** a drain's run starts as soon as a write that may hold an event it takes commits, rather
  than at its next `Interval`: tens of milliseconds on a quiet queue. Off unless set. The writer's process sends the wake
  after the commit (a rolled-back write sends none), a process working the drain's queue enqueues the drain's job as its
  schedule does (one live at a time, Oxbow's pause, timeout and retries as for any run), and a commit that lands while a
  run reads is delivered by the run after it. The schedule stays the backstop. Counted on `levee.events.runs` (by
  `levee.events.trigger`, `scheduled` or `wake`) and `levee.events.coalesced`. Turn it on once every worker runs this
  release; a process listening for wakes needs a jobs pool of 3 or more, refused at start otherwise
  ([Woken as it commits](docs/events.md#woken-as-it-commits), [the decision](docs/decisions/a-drain-woken-as-its-events-commit.md)).

### Levee.Http
- **`ProviderRequest.Delete` takes a body:** `Delete<TBody>(path, body)` and `Delete(path, ProviderContent)`, and the same
  two to a tenant's endpoint, as `Put` and `Patch` take one, for a vendor whose API requires a body on a DELETE (a webhook's
  removal naming what it removes). HTTP gives a DELETE's body no general meaning and some proxies drop it, so send one only
  where the vendor documents it ([guide](docs/providers.md#the-typed-client),
  [decision](docs/decisions/a-delete-that-carries-a-body.md)).
- **An SDK's call done once:** `ProviderClient<T>.SendAsync(call, sendId, landed, ct)` makes an `Acts.Once` action's call through
  its vendor's SDK, under Levee's marker, with the read that says whether an earlier send landed; for a vendor that takes no
  idempotency key and is reached by its SDK (Amazon SES). It was refused before
  ([guide](docs/providers.md#a-vendor-reached-by-its-sdk), [decision](docs/decisions/an-sdks-call-done-once.md)).
- **A 429 leaves an `Acts.Once` send unsent,** unless its request had no body or `Expect: 100-continue`: a later run sends it, where before it ran the landed read, and one answering
  `Unknown` ended it as `effect.may_have_acted`.
- **An `Acts.Once` action that answers `Unit` answers done once its marker landed, where its read answers `Unknown`:** it was
  `provider.unexpected_response`. Its marker lands only where its own read or SDK took the 2xx: one either made a failure of
  stays pending.

### Levee.Inbound
- **A delivery's job starts as the delivery commits:** a webhook's, a poll's and a held socket's jobs are inserted by
  Oxbow's own insert, which wakes their queue, where Levee's SQL inserted them with no NOTIFY and an idle queue left each
  waiting for its poll (`FetchPollInterval`, a second by default).

### Levee.Inbound.Host
- **A webhook's envelope holds a copy of the request's headers:** what reads them after the request ended (a filter past its
  timeout) still reads them.

### Levee.Oxbow
- **A job an operation enqueues to run now starts once the operation commits:** a busy queue no longer leaves it waiting up
  to a second for the queue's poll (`FetchPollInterval`). The cost is the enqueueing write's: each new job it enqueues to
  run now (`IJobs.EnqueueAsync`, `StartAsync`; not one `RunAt` later) sends its NOTIFY in the operation's transaction, a
  round trip of its own, where 1.2.1 sent at most one a queue per `FetchCooldown` (100 ms by default) from each process,
  decided as it inserted; and Postgres commits notifying transactions one at a time, so many enqueueing writes at once
  commit more slowly: an operation enqueueing one new job ran 9% fewer a second from one caller, 13% from 16 and 26% from
  64, on one laptop's Postgres 17 ([Oxbow's own](https://github.com/rkingon/Oxbow/blob/v1.2.2/docs/benchmarks.md#reading-them)).
  A write that enqueues nothing pays nothing.
- **A unique insert that meets a job waiting to run wakes its queue too (Oxbow 1.3):** its row is locked until the insert
  commits, so a fetch meanwhile passed it by. Such duplicates, a drain's woken run or a periodic run meeting the one queued,
  commit more slowly when many arrive at once: Oxbow measured about 1,500 a second from one writer, unchanged, 5,800 to
  3,800 from 8 and 8,200 to 3,300 from 32 ([Oxbow's own](https://github.com/rkingon/Oxbow/blob/v1.3.0/docs/benchmarks.md#reading-them)).
  An `IJobs` enqueue that Levee answers with its caller's job already queued sends nothing, as before.
- **A job staff retry starts as the retry commits**, rather than at the queue's next poll, and a job at Oxbow's ceiling of
  32767 attempts is answered `Spent` by Oxbow's retry, as before.

### Levee.Analyzers
- **LEVEE023 holds a DELETE's body:** a body given to `ProviderRequest.Delete` is a vendor's record, as one given to `Post`,
  `Put` or `Patch` is.
- **LEVEE023 refuses a DELETE declared `Acts.Reads`:** `ProviderRequest.Delete` made in an action that says it changes nothing
  at the vendor no longer builds (see Upgrading).
- **LEVEE023 allows an `Acts.Once` SDK call made with its landed read,** and refuses one made without it.

### Repository
- **No SQL of Levee's writes Oxbow's job table or names its channels:** `OxbowWritesTests` (in `Levee.Docs.Tests`) reads
  every string of the packages and refuses an insert, update or delete of the job table, or a channel of Oxbow's, written
  by hand, naming the function of Oxbow's to call; each exception stands where it says, with its reason.

## 0.26.0 (2026-12-27)

Native apps under `dotnet levee dev`. The dev sign-in page leads a native app's sign-in back to its registered redirect. `dotnet levee dev --public-url https://<tunnel>/` serves the Host that signs in at a tunnel's URL for a phone; every sign-in waits on this machine's approval of the code its page shows (`dotnet levee dev signin --challenge`), and the page goes on by itself once it's approved. `--port Name=https:NNNN` gives a Host its https, its issuer following, so two checkouts run side by side. An `AddLeveeAuthorizationCode` provider whose client is missing starts in Development and refuses only consents. Nothing to migrate.

### Levee.Cli
- **`--port Name=https:NNNN`:** dev gives a project its https port, and a Host's issuer pinned on this machine follows the
  port dev serves its scheme at, each web's authority with it, so two checkouts run side by side with no tracked file
  changed.
- **`dotnet levee dev --public-url https://<tunnel>/`** serves the Host that signs in at a tunnel's URL for a phone, its
  issuer and every web's authority this run; **`dotnet levee dev signin --challenge <code> --as <who>`** approves the one
  sign-in whose page shows that code, with no web running.

### Levee.Http
- **A consent provider whose client is missing starts in Development:** an `AddLeveeAuthorizationCode` provider whose
  client id or secret is unset logs why as the Host starts and refuses every consent with it, its addresses still held;
  anywhere else the start is refused as before. `AuthorizationCodeClient` takes the id and secret as `string?`.

### Levee.Identity.Host
- **The dev sign-in page reaches a native app's redirect:** under `dotnet levee dev`, the dev provider's page lets its form
  lead to a `NativeClientAsync` client's registered redirect (its private-use scheme, or its claimed link's origin), as it
  does to a web's callback, so a native app's sign-in through the page ends back in the app.
- **A phone signs in under `dotnet levee dev`:** a Host served at a tunnel's public URL (`--public-url`) has its dev
  provider answer there too, and every sign-in, at localhost as well, only by this machine's approval of the code its page
  shows (`dotnet levee dev signin --challenge`), the page going on by itself once it's approved, and the Host's lines
  saying each waiting sign-in's code. The Host refuses to start where its issuer isn't that URL, and fetches no third
  party's document from this machine while it's served.

### Docs
- **A native app in development:** the simulator, an emulator and a device, each with how it reaches and trusts the Host.
