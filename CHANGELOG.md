# Changelog

## 0.27.0 (2026-12-27)

Work starts when it's committed, and a webhook that isn't yours costs nothing to keep. A product-event drain can run as
soon as a matching write commits (`DrainOptions.WakeOnCommit`), its schedule staying as the backstop; a job an operation
enqueues to run now no longer waits for a busy queue's poll (Oxbow 1.2.2); and a source can decline a verified webhook
before its row and its job are written (`IInboundFilter<TRecord>`).

**Upgrading:**

- **Oxbow 1.2.2:** an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` in its own
  `Directory.Packages.props` pins 1.2.2, which `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. Oxbow's schema
  and the notifications it sends are unchanged, so a Host on 1.2.1 works the queue beside one on 1.2.2.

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

### Levee.Inbound.Host
- **A webhook's envelope holds a copy of the request's headers:** what reads them after the request ended (a filter past its
  timeout) still reads them.

### Levee.Oxbow
- **A job an operation enqueues to run now starts once the operation commits (Oxbow 1.2.2):** a busy queue no longer
  leaves it waiting up to a second for the queue's poll (`FetchPollInterval`). The cost is the enqueueing write's: each
  new job it enqueues to run now (`IJobs.EnqueueAsync`, `StartAsync`; not one `RunAt` later, nor a `Unique` duplicate
  skipped) sends its NOTIFY in the operation's transaction, a round trip of its own, where 1.2.1 sent at most one a
  queue per `FetchCooldown` (100 ms by default) from each process, decided as it inserted; and Postgres commits
  notifying transactions one at a time, so many enqueueing writes at once commit more slowly: an operation enqueueing
  one job ran 9% fewer a second from one caller, 13% from 16 and 26% from 64, on one laptop's Postgres 17
  ([Oxbow's own](https://github.com/rkingon/Oxbow/blob/v1.2.2/docs/benchmarks.md#reading-them)). A write that enqueues
  nothing pays nothing, and a vendor's delivery, whose job `Levee.Inbound` inserts in SQL with no NOTIFY, can still wait
  for the poll, as before.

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
