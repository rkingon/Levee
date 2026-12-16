# Changelog

## 0.16.0 (2026-12-16)

Developer experience: what an agent built, seen and run on a developer's machine. Under `dotnet levee dev`, everything outside the app's own processes and its database is a stand-in by default, Postgres always real, with a collector beside the app's processes that the CLI and one page read. Each call is traced: who called, each step, its SQL with every literal stripped, what it queued and how it ended, a refusal with its code and `Fix:`, never its input. Every provider declares what its sends reach in development (a stand-in, the vendor's sandbox, a local emulator, the real vendor with its reason, off or dropped), with record and replay, or the build stops (LEVEE205). A dev inbox captures every delivery, sign-in codes read on request; Levee's own dev provider stands in for every external scheme, a tenant's single sign-on included, signing in as anyone through the app's real callback, provisioning and admission. The queue in dev shows what's stuck and what failed, each attempt linked to the call that queued it, with a retry or a rescue. `dotnet levee diagram` draws the architecture from the build, what it can't prove shown as unknown, and `diagram diff` shows what a change does to it in its pull request. `dotnet levee dev ui` reads what the CLI reads (traces, inbox, jobs, catalog, diagrams) with a playground that runs an operation as anyone. Load is measured under a pool and PgBouncer, row-level security over tenants, sustained writes, a hot tenant and sign-in bursts; and a login behind a transaction pooler is declared, its sessions reaching Postgres itself.

**Upgrading:**

- **Under `dotnet levee dev`, a start scheme Levee's dev provider can't stand in for refuses the start:** one that's
  neither OAuth 2.0 nor OpenID Connect is named in `Identity:Dev:Real` in the Host's `appsettings.Development.json`, its
  own settings then used. Outside dev, a scheme's handler still needs what it asks for (`Google:ClientId` and
  `Google:ClientSecret` in a Host that registers `.AddGoogle(...)`, else every request is 500), a pipeline fixture's
  placeholders among them ([deploying](docs/deploying.md#from-015-to-016)).
- **Every provider says what it uses in development, or the build stops:** LEVEE205 names each `[Provider]` of a project
  that ships with neither a stand-in nor a `Dev =`, which is every provider written for 0.15: a
  `[StandIn(typeof(<YourApi>))]` class beside it, a `Dev =` of the other five, or, for one whose every action delivers, each
  marked `[Delivers]` with its capture. A pipeline test's Host, run as Development, then answers a provider whose wire it
  doesn't fake as the provider declares ([deploying](docs/deploying.md#from-015-to-016)).
- **Oxbow 1.2.0:** `Levee.Oxbow` and `Levee.Testing` take it; an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or
  `Oxbow.DataProtection` pins 1.2.0. No schema change ([deploying](docs/deploying.md#from-015-to-016)).
- **From 0.15:** [From 0.15 to 0.16](docs/deploying.md#from-015-to-016) has what an app changes, in order: the tool and
  the packages, Oxbow's pin, what each provider uses in development (LEVEE205), its pipeline tests, then
  `dotnet levee dev`. No table changes; sessions and data carry over.

### Levee
- **A Host under `dotnet levee dev` records each call it makes** for the checkout's collector: who called, each step
  (scope, authorize, admission, handler, audit, enqueue, commit, rollback), its SQL with every literal stripped, what it
  enqueued and how it ended, a refusal's code and who refused it, and a bug that was one of Levee's checks with its
  `Fix:` ([trace](docs/dev.md#trace)). Never its input, a failure's own message or a literal; nothing in a Host without
  the collector.
- **A job's attempt ends in its trace as its worker told the queue:** a failure after the call it dispatched (its discard
  not kept or delivered) is the attempt's outcome, not the call's earlier one; where the call's refusal or failure is why
  the attempt ended, its code, rule and fix stay.
- **A job's attempt says who it ran as and its span on every path,** a discard's included: the call it dispatches tells
  the attempt's record, its id and start kept.
- **A job's attempt ends in its trace as the queue was told: done, ended for good, put back, failed or stopped:** one
  refused and put back as its discard waited is no refusal yet; one whose discard was delivered is the refusal.
- **An attempt that resumes a pending discard runs as its caller in its trace,** as every attempt is once its caller is
  restored; the discard is still a call of its own.
- **A job's attempt is one record from its worker's first look to what Oxbow is told:** the call it dispatches is recorded
  into it, so what the worker ran before dispatching and how long the whole attempt took are the attempt's, not dropped.
  An inbound delivery's attempt is recorded from the worker's first look too, so one whose delivery couldn't be read is
  still a call.
- **A delivery sent by an operation that a code-bearing one sent is code-bearing:** a sign-in code handed to an operation
  of the app's own to deliver is listed without its subject or bodies, as one the sending operation delivers itself is.
- **A trace quotes no internal failure's words but those of a bug the call threw:** an internal failure a handler returns
  (a remote's, or one it forwarded in words of its own) is recorded by its code alone.
- **A Host's SQL is still listened for when a dev sink is made as the last one is disposed.**
- **The escape character of a quoted identifier's `UESCAPE` is a `?` in a trace's SQL,** as every other literal is.
- **A trace's kind is one a call is recorded as:** `event` is gone; an event a drain delivers isn't dispatched, and what it
  leads to is traced as its own call.

### Levee.EntityFrameworkCore
- **A Host handed dotnet levee dev's collector sends it what each call did**, with nothing to register; one handed it
  outside Development, or handed half of it, refuses to start.
- **A login behind a pooler in transaction mode:** `Postgres:Logins:<login>:Host` and `:Port` say where a login is
  reached when it isn't `Postgres:Host` (the pooler), and `Postgres:Logins:<login>:PoolMode=Transaction` declares the
  pooler; its pools then leave the reset on close to it.
- **`AddLeveePostgres<TContext>(listen: ...)`:** change signals are listened for on a data source of the app's own,
  reaching Postgres itself, while the operations go through the pooler; unset, on the context's connection as before.
  The listener is held to its login's ceiling (a second data source of the login's refused at start naming each holder,
  the listener among them), judged for TLS and probed for readiness on its own. A Host that declares
  a subscription and would listen on a declared transaction pool is refused at start
  ([behind a pooler](docs/deploying.md#behind-a-pooler)).
- **A host list is held to every route it may take:** a connection whose `Host` lists several (`pool1,pool2`) is refused
  where any of them, with its own port or the string's, takes a declared transaction pool's route.
- **A subscription's start check reads the context's own connection by its route:** a context whose connection no data
  source Levee made made (a connection string) is refused where its route (host, port, database and user) is one a
  declared transaction pool the Host holds takes, as a listener handed to `AddLeveePostgres` already was.
- **A route is read as Npgsql reads it:** a connection taking a declared transaction pool's route is told by Npgsql's own
  reading of both connection strings: every alias of a key (`Server`, `User ID`), a host's own port (`db:6432`) split from
  it, its default port, the database named for the user where none is, and a socket's directory in its own case. Levee's
  core compares them and reads no provider's settings.
- **A pipeline fixture from before 0.15.0 is told to write the credential leads:** the Host's refusal where its leads
  aren't the database's names the fixture's write, `LeveePostgresOptions.Sql = LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads, "<schema>")`,
  beside the Tool's and a migration's; [From 0.14 to 0.15](docs/deploying.md) says it too.

### Levee.Oxbow
- **Each attempt of a job, a process or an inbound delivery is a call of its own** in the dev trace, a retry a new one;
  a job's row names the call that enqueued it (`levee:call` in its metadata, only under `dotnet levee dev`), and each
  attempt is linked to it.
- **Refused at start on a declared transaction pool:** Oxbow working a queue on it without `o.PollOnly`, and a drain on
  it where the process works the drain's queue.

### Levee.AspNetCore
- **A webhook's route takes `dotnet levee dev inbound`'s replay** in a Host run under `dotnet levee dev`: signed for its
  connection inside the Host by the first scheme its source's verifier accepts (Standard Webhooks, Stripe, GitHub, Slack,
  Shopify), or a fixture's headers as the vendor signed them; a Host outside dev has nothing that reads it.
- **`MapLeveeOperations` proves the Host to dev's playground:** under `dotnet levee dev` alone, its group answers
  the `LEVEE-DEV-HELLO` method at the operations' own path with the run's token, so the collector sends a call only to the
  Host it started; it takes no path of the app's.
- **A Host dev handed its collector says where it maps its operations:** `MapLeveeOperations` on the app answers
  `LEVEE-DEV-OPERATIONS` at the root with the paths of its operations, proved with the run's token over them, so the
  playground needs no path typed for a Host that moved them ([the UI](docs/dev.md#ui)).

### Levee.Identity
- **Under `dotnet levee dev`, Levee's dev provider stands in for every external scheme**: those added at start
  (Google, Microsoft, any OAuth 2.0 or OpenID Connect handler) and those the app supplies. Its page, `/dev/sign-in` unless
  `o.Paths.DevSignIn` moves it, names who signs in, and the scheme's own handler and callback bring them back, so provisioning, vouched addresses,
  routing, a guest's merge and `Decides` run as they would; nothing is registered with the real provider: a scheme
  added at start needs no client id or secret, and one the app supplies names its client id as before
  ([sign in](docs/dev.md#sign-in)). `Identity:Dev:Real` names a scheme that stays the real provider. Composed only where
  dev handed the Host its collector, in Development; a start scheme that's neither OAuth 2.0 nor OpenID Connect, and not
  named real, refuses the start.
- **A sign-in code's delivery captured in Development is code-bearing**, read only by `dotnet levee dev inbox --code --to`;
  an invitation's too.
- **Refused at start on a declared transaction pool:** sign-in's login, whose sweep and consents hold session locks.
- **The dev provider holds a challenge to the options its handler is handed:** the client and callback the picker checks a
  stood-in scheme's challenge against are read from its options as the start checks them, so a callback the app moves
  after `AddLeveeIdentity` is the one expected; an OpenID Connect scheme whose flow is no longer a code by query refuses
  the start.
- **A dev sign-in's log names its scheme alone:** who signed in is no longer written to the Host's log.
- **The dev provider refuses at start an OpenID Connect scheme it couldn't answer:** one whose tokens for the client its
  challenge names fail its audience check, whose authorization request is sent by a form post rather than a redirect, or
  that requires pushed authorization. The refusal says which.
- **The dev provider's start check takes an OpenID Connect audience as the handler does:** by the token validation's own
  audience check, so a trailing slash and an audience validator of the app's own are honoured.
- **The dev provider stands a scheme in by post-configuring its options:** under `dotnet levee dev`, a stood-in scheme's
  options are pointed at the dev provider by a post-configuration, so whatever options factory or monitor the app
  registers builds them as it would, and nothing of the app's is replaced. The app's own authentication service is
  decorated in place, its lifetime and the container's ownership kept, and every other registration of it kept. The
  start reads each stood-in scheme's options as its handler is handed them and refuses where they don't reach the dev
  provider alone (its endpoints, and the backchannel and discovery it gave them): a factory or monitor that skips the
  post-configuration, or a post-configuration of the app's after `AddLeveeIdentity` that points them back.
- **The dev provider's start check holds each options instance to what it was given:** a scheme's options built again
  (a request's snapshot beside the monitor's) are each checked against what the dev provider put in that instance, so
  neither is refused for the other.
- **The authentication service is decorated where it answers:** the last registration of it, by its place, even where
  one registration is in the collection twice.
- **The dev provider's page signs people in from a browser:** it sends no referrer, so a browser posts its form as `Origin: null`,
  which the page refused, every choice a 403. The form now carries a token of the page's own, derived from its challenge's
  binding, and a post is refused without it or from another origin; `Origin: null` is taken with the token
  ([sign in](docs/dev.md#sign-in)).

### Levee.Web
- **A web's host forwards no cookie to its Vite in Development:** the site's cookies grown large no longer have Vite
  answer `431` for every module.

### Levee.Http
- **Every provider says what it uses in development:** a stand-in by default, `[StandIn(typeof(<YourApi>))]` on a class
  implementing the generated `I<YourApi>StandIn`, one member per action that isn't a delivery (an action without an
  answer doesn't build), answering a value or a vendor's failure (`Vendor.NotFound()`, `RateLimited`, `Timeout`,
  `Down`, `BadAnswer`, `Refuses`, `Recorded`); or `[Provider(..., Dev = DevUses.Sandbox)]`, `Local`, `Off` (every
  action fails as the vendor down), `Drop` (every action answered as sent, nothing sent, logged with its secrets left out) or `Real` with a `Because`
  ([in development](docs/providers.md#in-development)). Answered at the transport's edge, so timeouts, retries, once
  markers, billed records and logs run as they do for the vendor; named scenarios per run. In a Host whose environment
  is Development alone: a Host handed a run's choices anywhere else refuses to start.
- **A pipeline test's Host run as Development answers each provider as it declares**, its stand-in by default;
  `AddLeveeVendorWire` still fakes a provider's wire, and nothing of Development's meets a faked one.
- **`[Delivers(DeliveryChannel.Email)]` on a provider action, and its capture,
  `services.AddLeveeDelivery<TClient, TBody>(nameof(TClient.Action), body => new DevDelivery([...]) { Subject = ..., Text = ... })`**
  (a third argument, the vendor's record, for an action that reads one): in Development each send is answered at the
  transport's edge, never sent, and offered to `dotnet levee dev`'s inbox; its retries, once marker, billed record and logs
  run as against the vendor. A declared delivery with no capture, or one sent through the vendor's SDK, is refused before
  anything leaves ([the inbox](docs/dev.md#inbox)).
- **Each provider call is a step of its call's dev trace:** captured, passed through or refused, with the vendor's status.
- **A provider's way in Development is held alike by the build and the Host's start:** a test project's provider (any
  of `UnitTest`, `PipelineTest`, `BrowserTest`, `TestSupport`) is sent to its vendor where it declares nothing and has
  no stand-in, as the build holds it to nothing; a provider declaring `DevUses.StandIn` whose every action is a
  `[Delivers]` starts, as it builds; a `Dev` none of the six name stops the registration. A provider's actions are its own
  methods and the instance methods it inherits, as a send finds them by its method's name: never a base's static, nor an
  explicit interface implementation.
- **`--record` keys a request by the request as it was sent, never its record read again:** its method, its request
  target as resolved (the provider's base included, a tenant's endpoint as it resolves, no fragment, a credential left
  out only where it was placed), the headers its action sets (`Accept-Language`), its connection, its key and its body
  as written (a time's offset as sent) with each value its record marks `[Secret]` blanked, hashed so none of it is
  kept. Two requests differing in a member merely named like a
  credential (`productKey`), or in a query that a header's credential shares a name with, are two recordings; one whose
  only change is a `[Secret]` that rotates finds the old.
- **A recorded answer is kept from the bytes the vendor sent, held to the record its action reads:** never written again
  from the record, so no getter of its runs, and only where the action's own read takes it before and after its secrets
  are replaced. Anything else (an empty body for a record, a secret its record's constructor refuses the marker of, a
  number named like a token, a keeping that fails anyhow) is passed through for the action to read as sent, the log
  saying why. One past the provider's cap fails as it would unrecorded; a replay is traced as captured, not passed
  through. A value its record marks is its marker wherever the vendor wrote it, the whole of one a converter writes
  included (a list's element, a dictionary's value, the body itself); a value whose marks its record can't tell (a
  declared type a marked derived one stands in for, an object or a list a converter of the app's reads as it will) is
  neither kept nor shown. A dropped send's log is written from its bytes the same way, and shows "a body, not shown"
  where the record handed isn't its declared type, or holds a value its declared type can't be sure of (one whose type
  isn't sealed, a converter's included, or a member its own converter writes), so an override's mark is never missed.
- **A recorded send that fails before it leaves takes its credential off the request,** as any other send does.
- **A delivery's capture says its shape whole:** `AddLeveeDelivery<TClient, TBody, TAnswer>` for an action that reads the
  vendor's answer, every type argument written, and no member for a delivery on the provider's stand-in.

### Levee.Cli
- **`dotnet levee dev signin [WEB] --as EMAIL|SUBJECT [--scheme] [--tenant] [--client] [--path]`:** arms the next
  sign-in through the dev provider, good once for two minutes, and opens the web's sign-in (`/sign-in` unless `--path`
  names where the web moved it).
- **`dotnet levee dev --real|--off|--record <provider>` and `--scenario <provider>=<name>`** choose per run, without
  code; `--record` sends through once with a development credential and keeps the answers in the checkout (gitignored,
  no credential kept) for the stand-in to replay ([providers in dev](docs/dev.md#providers)).
- **`dotnet levee generate adapter`** scaffolds the provider's stand-in.
- **`dotnet levee diagram diff <BASE.json> <HEAD.json>` and `dotnet levee diagram --diff <ref>`:** what a change does to
  the app's architecture, as markdown for its pull request: operations and subscriptions, tables and their isolation,
  ports, vendors and what each uses in development, references, modules, clients; only what changed, an unknown said as
  unknown with its reason. `--diff` builds the Host at the ref in a temporary git worktree and compares it with the
  working tree ([what a change does to the architecture, shown before its files](docs/decisions/what-a-change-does-to-the-architecture-shown-before-its-files.md)).
- **`diagram` builds and evaluates in the directory it's run from** (`--diff`: each side's Host directory), so the SDK
  that checkout's `global.json` names builds it.
- **A model `diagram diff` reads is refused unless it's a whole v 1 model**, naming what's wrong and how to write it again.
- **`dotnet levee diagram [HOST] [--json | --mermaid | --c4] [--view modules|roles|operations|data]`:** a Host's
  architecture read from its build, as `catalog` reads it: its projects by role and their references, its modules, the
  operations and subscriptions it serves, its ports, adapters and vendors (each with what it uses in development), the tables its migrations make and the
  isolation each installs (read from each migration's `Up` as compiled), and the clients and Tool its solution lists
  beside it. `--json` is the model (v 1), in a fixed order; what the build doesn't prove is unknown, saying why
  ([a diagram of the app, read from its build](docs/decisions/a-diagram-of-the-app-read-from-its-build.md)).
- **`catalog`'s read of a build directory takes its assemblies in name order**, so which of two copies wins is the same
  on every machine.
- **`dotnet levee dev` runs the checkout's collector** on 127.0.0.1, with a token new each run, and hands each Host it
  runs in Development its URL and token (`LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`), removing both from every other
  process it starts; a second `dotnet levee dev` of the checkout joins it ([the collector](docs/dev.md#the-collector)).
- **`dotnet levee dev trace` and `dotnet levee dev inbox`** read what the Hosts did and the deliveries they captured;
  **`dotnet levee dev ui`** opens the collector in a browser at its checkout's own origin, through a URL good once.
- **`dotnet levee dev --named-origins`:** each web at its own name under localhost (`http://site.localhost:<port>`),
  so its cookies are its own ([origins and cookies](docs/dev.md#origins-and-cookies)).
- **`dotnet levee dev inbox [--to] [--channel] [--last N] [--json]`** lists the captured deliveries, and
  **`--code --to <address>`** the newest code sent to that recipient.
- **`dotnet levee dev inbound <route> --file <payload> [--header "Name: value"]... [--host]`** replays a vendor's webhook
  through the Host's own route ([replayed](docs/dev.md#a-vendors-webhook-replayed)).
- **`dotnet levee dev jobs retry <id>` rescues a stuck job:** a running one quiet for two minutes is asked of Oxbow's
  rescuer for the attempt read (`POST /jobs/{id}/retry?attemptedAt=`, answered 202), and the app's leader applies it on
  its next pass; one heard from lately, or on a newer attempt, is still refused. A job shows `rescueRequestedAt` while
  the request stands ([jobs](docs/dev.md#jobs)).
- **`dotnet levee dev jobs [--failed] [--stuck]`** lists the checkout's queue newest first, read by the collector from
  dev's database as the jobs role through Oxbow's own client; **`dotnet levee dev jobs <id>`** shows one job's attempts
  (how each ended, what it threw by type, Levee's own code) and the call that enqueued it; **`dotnet levee dev jobs retry
  <id>`** runs one that isn't running again ([jobs](docs/dev.md#jobs)).
- **`dotnet levee dev trace [--last N] [--operation NAME] [--refused] [--json] [CALL]`:** a line a call, newest first,
  a refusal's rule and fix beneath it; one call whole by its id, with the attempts of the jobs it enqueued. The
  collector's `/traces` takes `operation=`, `status=` and `linked=`.
- **`dotnet levee dev ui`** opens the collector's page: traces, the inbox (a delivery's HTML in a sandboxed frame, a code
  only when asked for), jobs and a retry (a stuck one rescued, for the attempt shown), the running Host's catalog and its Mermaid diagrams (drawn offline from the
  tool's own copy), a web's sign-in, and a playground that runs an operation on a Host through its own operations'
  route (`/ops`, or the path named beside the Host and kept), as the claims given or a token the Host issued ([the UI](docs/dev.md#ui)).
- **`dotnet levee dev signin` always holds its arm to the web's client:** `--client`, else the `Identity:ClientId` the web's
  appsettings name; a client kept in user secrets or the environment takes `--client`, and with neither nothing is armed
  (the collector refuses an arm without a client too), so another web's sign-in can't take it.
- **No process dev starts but a Host it runs in Development inherits the shell's handoff:** the solution's build, a
  package install, git and docker are started without `LEVEE_DEV_COLLECTOR`, `LEVEE_DEV_TOKEN`, `LEVEE_DEV_PROVIDERS` or
  `LEVEE_DEV_RECORDINGS`, whatever the shell that ran it holds.
- **`dotnet levee dev inbound` waits out the collector's own wait on the Host,** so a Host that answers in 12 seconds is
  answered as it answered; where the collector took the replay and its answer is lost, it says the delivery may have been
  taken, not that no collector runs.
- **`generate` reads no `[Operation]` from a file with a conditional block, or of a type declared twice,** and says so,
  rather than guess which declaration builds.
- **`dotnet levee diagram` proves nothing of a migration that keeps its `MigrationBuilder` in a local or a field:** what
  calls through that copy make, drop or change isn't read, so its context's tables are unknown from there, not listed as
  they were.
- **The collector's `/model?host=` takes a Host's assembly name as its build names it** (an `AssemblyName` of its own
  included), and its answer to several Hosts lists each by it.
- **`dotnet levee dev` reads a Host's environment file as the Host spells it:** `DOTNET_ENVIRONMENT=development` reads
  `appsettings.development.json`, as the Host does on a file system whose names have a case, in every read that decides
  the Host's database and its logins.
- **`dotnet levee dev signin` holds its arm to the client the web runs as:** dev reads each web's `Identity:ClientId` as it
  starts it (its environment, launch profile, user secrets and settings files, as the web's configuration composes them)
  and `signin` takes that, never a settings file's value the web's environment overrides; where dev read none, `--client` is
  required and nothing is armed without it.
- **`dev ui` and `dev signin` open the browser without the shell's handoff:** through the platform's own opener, started
  as every other process dev starts.
- **`generate` reads no `[Operation]` from a file with any line beginning `#`** (whatever whitespace C# allows before it),
  never telling one directive from another.
- **`dotnet levee diagram` gives no list of a context's tables it can't prove:** where a migration keeps its
  `MigrationBuilder` in a local or a field, or writes over it, that context's tables are left out and its count is unknown
  (the model's new `inventories`, one per context, a known count where every migration was read); decided before any table
  is read, so a drop on a builder of its own removes nothing. `diagram diff` and the Mermaid views say so.
- **The collector's `/model?host=` takes an assembly's name first,** a Host's name in the run or its project only where no
  assembly is named so, and offers a `?host=` only where it chooses that Host alone.
- **A replay whose reply never came says so plainly:** "No reply was received. The Host may have taken the delivery."
- **`dotnet levee dev` takes a launch profile's spelling of the environment over the one inherited:** where the two
  differ only in case, the settings file is read by the profile's, as the Host it starts reads it.
- **`dotnet levee diagram` lists no table, and gives no count, that raw SQL, a helper, a branch or a name at run time
  leaves unproved:** a context where one ran has an unknown count of tables, and a table made before it is listed only
  where a call read acts on it after.
- **`diagram diff` reads no table as added or removed where its context's list isn't proved on either side:** it says
  the count changed to or from unknown, and counts nothing else of it.
- **`generate` sees a directive after a comment a bare carriage return ends:** a file's directives are found in its
  source as written, and a `//` comment ends on every line terminator C# has.
- **`dotnet levee dev` names a web's client as the web reads it in the one environment it runs in:** its launch
  profile's environment over the one it inherits, its user secrets only in Development; where the web is given both
  environment variables and they differ, no client is named, so `dev signin` asks for `--client`.
- **A rescue never runs a finished job again:** `POST /jobs/{id}/retry?attemptedAt=` (the UI's retry of a running job, and
  `dotnet levee dev jobs retry` of one) asks Oxbow's rescuer for that attempt and nothing else, so a job that completed
  between its read and the retry is answered 409, not made available again. The UI names the attempt only for a running
  job ([jobs](docs/dev.md#jobs)).
- **A webhook's replay rides the connection its Host proved itself on:** as the playground's call does, so a process that
  takes the Host's port after the `LEVEE-DEV-HELLO` never receives the delivery; a replay whose answer never comes is
  said to have maybe been taken, and isn't sent again.
- **`dotnet levee dev signin <web> --as <email>` arms the collector:** the CLI wrote the arm without the members it left
  null, which the collector refused; it now writes every member, as a Host does.
- **The playground sends an operation's input as it's written:** a number past what JavaScript holds exactly (an id past
  2^53) went as another.
- **`dotnet levee diagram <assembly>` refuses an assembly that isn't a Host's,** as a project or a build's directory
  already did.
- **`dotnet levee diagram diff` refuses a model v1 never writes:** a dev choice it doesn't know, a reason on a choice
  other than `real`, or a fact that says neither what proves it nor why nothing does.
- **The collector keeps no connection pool for a queue it couldn't verify,** however often the UI polls it.
- **`dotnet levee dev` reads where a login is reached as the Host does:** a Host whose login has a `Host` or `Port` of its
  own under `Postgres:Logins` (a pooler in front of the database) keeps its database, as one naming `Postgres:Host` does.
  Dev gave it the database it provisions, whose settings that login's own then overrode, so the Host connected to its
  own server with the provisioned database's name and roles.
- **The playground shows an answer as the Host sent it:** indented from its own text, so an id past 2^53 shows as
  itself, not another.
- **A webhook's replay reads its Host's answers only to a cap:** the hello's proof and a refusal's message are read as
  they come, as the playground's are, so an answer that's large or never ends is answered by its status, not waited out.
- **A diagram's fact can't lose its source however it's made:** a `with` is held to the same rule as the constructor,
  so the model `dotnet levee diagram --json` prints is always one `diagram diff` reads back.
- **What a job's attempt threw is found by its job and attempt:** a job attempt's trace names both (`job`), and
  `dotnet levee dev jobs <id>` joins its row's errors by them. A trace id joined them before, which is absent where nothing
  listens and can be shared by attempts, so the type went missing or another attempt's was shown.
- **An operation's name is read from its `[Operation]`, never a comment:** the tool reads a Contracts project's source
  with its comments blanked, so an old name in a comment beside the attribute, or a declaration commented out, isn't
  read. A name written other than as a plain literal is still refused.
- **A replay keeps the status its Host sent:** a refusal whose body stalls is answered by its status after a few seconds,
  its message left unread, not by a 504 at the replay's deadline.
- **The playground's answer pane stays linear:** indentation is built in one pass, and an answer nested so deep its
  indentation would pass 2 MiB is shown as it was sent.
- **`dotnet levee dev` reads a Host's settings from its configuration, composed as its default builder composes it:**
  `appsettings.json`, `appsettings.<environment>.json`, its user secrets in Development, the variables it inherits and its
  launch profile's, each read by the configuration's own provider. A key in any case, a number (`"Port": 6432`), a blank
  that wins over the value beneath it, and a login of any name are read as the Host reads them, and a login's `Host` and
  `Port` by `LeveeDataSource`'s own rule. A Host whose server is its own keeps its database.
- **An operation's name is read from its source only where the text settles it:** one `[Operation]` of plain literals,
  with nothing but attributes between it and its record. Where there's more than one, a conditional block (`#if`), a
  raw or interpolated string (or a verbatim one with an escape) in it, or anything else between it and the record,
  `generate` refuses and says which, rather than guess the name a generated test stubs.
- **What a job's attempt threw is taken only from its own queue:** a job attempt's trace names the queue (server and
  database) with the job and the attempt, and `dotnet levee dev jobs <id>` joins only records of the queue it reads, so
  another run's database can't lend its job 9's exception. Where two records match, neither is taken.
- **The playground starts with an empty claim, `sub` suggested:** a form left as it starts calls as anyone, rather than
  being refused for a claim with no value.
- **A playground call whose Host never answers its proof says nothing was sent,** within its deadline.
- **`dotnet levee dev` reads a Host's host configuration and the user secrets its build names:** the variables prefixed
  `DOTNET_` (and `ASPNETCORE_`, for a Host on the Web SDK) are read beneath its settings files, as its default builder
  reads them, so `DOTNET_Postgres__Logins__reports__Host` names a server of its own. Its user secrets are those of the id
  MSBuild evaluates for it (`UserSecretsId`, set in its project, the app's Directory.Build.props or an import), the one
  the SDK compiles into the Host, read where the Host reads them.
- **Development's known limits are written down:** [Known limits](docs/dev.md#known-limits) names each place dev refuses
  or says unknown rather than guess, and the few where it can still read wrongly:
  - a job attempt's cause after a second, code-less failure;
  - `generate` reading an operation's name from plain source alone;
  - `diagram`'s table inventory where a migration's builder escapes or raw SQL changes tables, and a table raw SQL
    dropped read wrongly afterwards;
  - what `--record` keeps and a dropped send's log shows;
  - the schemes dev sign-in refuses to stand in for, an app's token-reading `AudienceValidator` among them;
  - `dev signin`'s `--client` where dev can't read the web's client id, or reads a launch profile's empty or expanded
    environment as written;
  - a model saved by a 0.16 prerelease, to be regenerated.
- **`dotnet levee dev inbox --code --to` shows the newest code sent,** whichever Host's push reached the collector first:
  `/codes` answers newest sent first.
- **`dotnet levee dev` never chooses again a port Docker refused:** where Docker refused the port a checkout's database was
  made on (another container bound it between dev's look and Docker's bind), dev tried the next with that refused port
  still preferred, so a host probe that called it free sent dev back to it until its tries ran out. Every port Docker
  refused in a start is now passed over.
- **`dotnet levee dev --off|--real|--record|--scenario` is held to the providers the Hosts' builds compiled,** read
  once the run has built (or from the build there is under `--no-build`): never a declaration's source text.
- **`dotnet levee diagram` lists a provider's inherited actions,** as its sends find them, and says `captured` for a
  provider declaring a stand-in whose every action is a delivery, as Development answers it.
- **`dotnet levee dev ui --no-browser` and `dotnet levee dev signin --no-browser`** print the URL and open nothing, for a
  browser of your own: an agent driving one no longer loses the one-time URL to the system's browser.
- **The playground calls as anyone:** without claims or a token, the call carries no credential, so an operation anyone may
  call runs on any Host, a Host on Levee.Identity too, which refused every call without a token.
- **The playground calls where the Host says its operations are,** unless the call names a path, `/ops` for a Host that
  can't say; the answer names the path it went to.
- **A `dotnet levee dev` started in the background stops on SIGINT:** a shell without job control starts it with SIGINT
  ignored, which the runtime then left ignored, so SIGTERM alone stopped it. `$!` is the SDK's process that runs the
  tool, which passes on SIGTERM alone: `kill $!` ([the collector](docs/dev.md#the-collector)).
- **`dotnet levee dev --help` reads in sections:** its processes, ports, settings, environment, failures, database,
  collector, origins, providers and stopping, each a paragraph.
- **A web's generated tests start it with its identity provider's settings:** `generate form`, `generate action`,
  `generate live` and `generate web` give every web test factory `Identity:Authority`, `ClientId` and `ClientSecret`,
  which a web that signs in through the Host (Levee.Identity) reads as it starts, one moved to it after its tests were
  written included; their tests answered 500 without them.
- **`--operation` takes the operation as the catalog spells it,** `notes.create`, or its type, `CreateNote`; one that
  isn't declared is told the `generate operation` that writes it, with the name where it goes. An operation whose
  `[Operation]` names it by a constant is refused, writing nothing, rather than its test stubbed under another name.
- **The generated `StubPlatform` reads the operation off the path's end,** so it serves a web whose platform moved
  `o.Paths.Operations` (and its client's `Prefix`). One written before keeps reading `/ops/`: replace its
  `Replace("/ops/", ...)` line with the one `generate web` writes now.
- **A job's attempt that failed as a bug names the type its operation threw,** as the attempt's own trace in the
  collector records it, never read from the attempt's error text; `dotnet levee dev trace` shows it (`threw`).
- **A provider whose every action delivers is `captured` in development,** not `standin`, in `diagram`, the dev page's
  catalog and `diagram diff`; a saved model with it is read only by this CLI or later.

### Levee.Analyzers
- **LEVEE205, LEVEE206, LEVEE207:** a provider declares what it uses in dev; `Drop` only where every action answers
  nothing; `Real` says why.
- **LEVEE020 refuses a stand-in registered by hand** (`StandInRegistry.Add`): the generated registration adds each
  `[StandIn]` class.
- **[LEVEE208](docs/rules.md#levee208-a-deliverys-capture-names-a-delivery):** a delivery's capture names an action marked
  `[Delivers]`.
- **[LEVEE209](docs/rules.md#levee209-a-delivery-is-a-provider-action):** `[Delivers]` is on a provider action.
- **LEVEE205 refuses a `Dev` none of the six name** (`(DevUses)42`), stand-in or not, and counts a provider's actions as
  the Host does: inherited instance methods, never a base's static or an explicit interface implementation.
- **LEVEE020 refuses the generated `I<YourApi>StandIn.AddStandIn` called by hand,** as it does `StandInRegistry.Add`.
- **A provider's stand-in interface names only what it can:** internal where a record it names is, an answer read as a
  record it can't name (a private nested one, a file-local one, or one nested in a type constructed of either) taken in
  the wire's form, and none for a provider it can't name, so the provider builds. An inherited action has its member too.
- **Generated code is stamped with the release that generated it,** `GeneratedCode("Levee", "<version>")`, not `0.0.1`.
- **LEVEE127 says how a test sends a webhook's operation:** as the connection the delivery came for,
  `InboundCallers.InScope(...)` (or `UnderParent`); a test posting the delivery to its route still credits none
  ([why](docs/decisions/a-route-test-credits-a-hooks-operations.md)), and [Testing it](docs/inbound.md#testing-it)
  shows both.

### Docs
- **[Developing locally](docs/dev.md#sign-in):** signing in under dev, and which schemes stay real
  ([the decision](docs/decisions/a-dev-provider-stands-in-for-every-external-scheme.md)).
- **[In a pull request](docs/shape.md#in-a-pull-request):** `--diff`, and a GitHub Actions job that posts it as a comment.
- **[The examples' architecture](docs/reference/architecture.md):** the docs' examples, drawn by `dotnet levee diagram`
  from their build. [The shape of an app](docs/shape.md#seen-whole) says how to draw your own.
- **[Developing locally](docs/dev.md):** the collector, and what stands in under `dotnet levee dev` for what the app
  doesn't own ([the decision](docs/decisions/local-development-stands-in-for-what-the-app-doesnt-own.md)).
- **[Developing locally](docs/dev.md):** the inbox, and a vendor's webhook replayed
  ([the decision](docs/decisions/a-providers-delivery-lands-in-the-dev-inbox.md)).
- **[Developing locally](docs/dev.md#jobs):** the queue under `dotnet levee dev`
  ([the decision](docs/decisions/dev-reads-the-queue-and-retries-a-job.md)).
- **[Developing locally](docs/dev.md#trace):** the trace, and what it never holds
  ([the decision](docs/decisions/a-trace-of-each-call-in-development.md)).
- **[Developing locally](docs/dev.md#ui):** the UI, what each part reads, and the playground's caller
  ([the decision](docs/decisions/dev-ui-reads-what-the-cli-reads.md)).
- **Load results:** [Benchmarks](docs/benchmarks.md#load-results) has the load tests' first full run, on the machine it
  names, and what each number means for an app: the pool's size, PgBouncer in transaction mode, the tenants and rows
  row-level security reads, a hot tenant, sustained writes and bursts of sign-ins. Transaction-pool isolation held.
- **[The scope's policy read once a statement](docs/decisions/the-scope-policy-read-once-a-statement.md):** open; the
  policy reads the scope's settings for every row, which a statement over many of one tenant's rows pays for.
- **Load tests:** [Benchmarks](docs/benchmarks.md#load) has how to run `benchmarks/Levee.LoadTests` against Postgres and
  PgBouncer in transaction mode (its compose file beside it), what each scenario measures (the pool's size, row-level
  security against tenants and rows, sustained writes, a hot tenant, sign-in bursts) and an empty results table until
  the first run. Through PgBouncer only the operations are pooled: the app login is declared `PoolMode=Transaction`, and
  Oxbow's queue, the drains' locks and `LISTEN` (`listen:`) stay on direct connections
  ([load measured under a pool](docs/decisions/load-measured-under-a-pool-and-a-hot-tenant.md)).
- **[Benchmarks](docs/benchmarks.md#load)' hot tenant is told by its workers:** `--hot-share` splits the workers, each
  keeping to its tenant, not the calls; the run reported is 58 workers on the hot tenant and 6 on six of the others, its
  table the successful calls a second of the operations shown. The sustained run's jobs are said to have none remaining
  failed at the drain, which is what its count reads.
- **The sub-folder nginx config forwards the port:** `X-Forwarded-Host $http_host`, since `$host` drops a non-default one.
- **[From 0.15 to 0.16](docs/deploying.md#from-015-to-016):** the upgrade, step by step.
- **[Sign-in in development](docs/sign-in.md#in-development) is 0.16's:** a code is read in `dotnet levee dev`'s inbox,
  the vendor's adapter captured; an outbox of the app's own is for a Host run without dev; external schemes are the dev
  provider's under dev, and anywhere else need what their handler asks for.
- **[What a pipeline fixture sets](docs/testing.md#you-write):** in a Host that registers Google, its client id and
  secret, without which every request is 500.
- **[Load](docs/benchmarks.md#load):** `--duration` is each cell's, how many cells each scenario runs, that nothing prints
  until it's done, and a four-and-a-half-minute first look at the pool.

### Repository
- **`benchmarks/Levee.LoadTests`:** every scenario runs. The runner's database is marked by a comment Postgres takes, and
  PgBouncer's version read as its console reports it. `rls` checks what each read returned and has the owner set the
  scope as the app does, so the difference is the policy's. `sustained` runs Oxbow's default 100 workers (4 capped the
  queue at about 40 jobs a second, below what it measures) and drains until nothing waits or runs. `signin` fails unless
  an unreported first burst of each step succeeds, and holds its keys in memory (a certificate's key on macOS signed about
  a hundred times a second for the whole process).
- **`benchmarks/Levee.LoadTests`:** `dotnet run --project benchmarks/Levee.LoadTests -- <scenario>` for `isolation`,
  `pool`, `rls`, `sustained`, `hot`, `signin` or `all`; it proves transaction-pool isolation before reporting any pooled
  number, and exits 1 if it doesn't hold.
- **The hot-tenant load scenario fails where its lock sampler fails:** a sampler's query or connection failure was
  written as no session waiting.
- **A replay through a webhook's own route is tested as the app's role:** signed with its connection's key and verified
  by its source's own verifier, and refused where no scheme dev signs with verifies or no connection has the keys.
- **Five tests that failed at random hold what they claim:** the dev trace's secret is one no timestamp or id is written
  with; the two-checkout Docker test accepts a stopped database made again on another port when something took its own,
  its data kept; the web's shared-refresh test holds the session's reads until five have read it, rather than waiting 100 ms,
  and asks that each refresh token be presented once (a request reading the session after the refresh rightly refreshes
  the next generation when it rechecks on every request); the Examples' Tool deploy, its web's client registered, runs once in the fixture before the Host
  starts, not in the funnel's test on the database the other tests write in; and the snippet tests read the references of the configuration
  they were built in, not the newest manifest.
- **`hot` reports each group's workers, the tenants they kept to and every call they completed,** a call that threw
  included (each step keeps the worker that sent it), and refuses a `--hot-share` that leaves the hot tenant or the others
  without a worker.
- **`sustained` counts every job discarded or waiting to be retried at the drain,** a first attempt's retry included.
- **An installation of 0.15.0 is upgraded from in the tests:** its schema and grants as its own CLI prints them.

## 0.15.0 (2026-12-15)

Hardening before a release candidate, and the docs written for who reads them. Every isolation compares its scope, partition and parent keys exactly, with an upgrade that moves installed policies and refuses what it can't. A guest's work moves exactly once, by its web's own sign-in, and stays the guest's on any refusal, lost or reordered answer or second tab, to a written guarantee a model-based test checks; a web's session is kept behind one credential with every update conditional on the session it read. An app owns every URL and every page its users see: each path Levee maps is a plain default the app moves, the sign-in pages are its own components, and everything works under a path base behind a proxy. An app's credentials carry its own prefix; tests split into unit, pipeline and browser projects; a queue's readiness comes from Oxbow's own status; the brief is a short index with each need fetched by `--need`; every need has a guide section saying what's held and what the app decides; and the front page says Levee is built for agents and governed by architecture, each guarantee linked to what holds it.

**Upgrading:**

- **A web that signs in names every page its sign-in answers with, or it doesn't start:** in `AddLeveeWeb(o => {
  o.Pages.SignOut<SignOut>(); o.Pages.SignInFailed<SignInFailed>(); o.Pages.SessionUnavailable<SessionUnavailable>(); })`,
  and `o.Pages.DevelopmentSignIn<DevelopmentSignIn>()` beside Development's sign-in. Each page is a component of the web's,
  `@inherits LeveePage<SignOutState>` (`SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`), in its
  own layout, its forms `<PostForm To="@State.SignOut">`; `dotnet levee generate web` writes all four for a new web, and the
  start's refusal shows the shape. A 0.14 web's document is its `App.razor`, so it has no layout for them (`<Shell>`
  answers RZ10012): the document moves into `Components/Shell.razor`, `@ChildContent` where `<Routes />` was under a
  `[Parameter] public RenderFragment? ChildContent`, and `App.razor` becomes `<Shell><Routes /></Shell>`
  ([deploying](docs/deploying.md#from-014-to-015)). `/_levee/...` answers nothing: the web answers at `/sign-in`, `/sign-out`, `/sign-in/continue`,
  `/guest` and `/live/recheck` unless `o.Paths` moves one, so a link or test that named `/_levee/...` names the web's own
  path ([decision](docs/decisions/an-apps-routes-are-its-own.md)).
- **`LeveeSignIn.SignInPath`, `SignOutPath`, `GuestPath`, `LeveeDevelopmentSignIn.Path` and `LeveeSignInOptions.SignInPath`
  are removed:** `o.Paths.SignIn` and its siblings, plain defaults the app moves, take their place.
- **A return address outside the web's path base is its root:** under `/app`, `returnUrl=/other` (or a dot segment that
  leaves `/app`) goes to `/app/`, as does every fallback that went to `/`; a `Referer` or `HX-Current-URL` outside it is
  never a page to go back to.
- **An app declares the prefixes of the credentials it hands out; Levee has none of its own:** once, in a property it
  composes with, `o.CredentialLeads(<App>Credentials.Leads)`, `public static CredentialLeads Leads { get; } = new
  CredentialLeads { RegisteredClients = new("<app>_"), ThirdPartyClients = new("<app>c_"), ApiKeys = new("<app>k_") }`, and
  the owner writes the same after `UpgradeLeveeSchema()` and before Levee's grants run again: its Tool, from that
  declaration, `LeveeSchema.CredentialLeads(<App>Credentials.Leads)`, or, where the app's migrations write them instead, a
  migration of their own, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))`. A Host whose leads differ from the database's doesn't
  start, nor one that reads API keys (`AddLeveeApiKeys`) or registers clients at `connect/register` with no lead for
  them; `IApiKeys.IssueAsync` and `IRegisteredClients.IssueAsync` with none are refused at the call
  ([an app's credentials carry its own prefix](docs/decisions/an-apps-credentials-carry-its-own-prefix.md)).
- **Levee's schema is upgraded, as the owner, before a Host starts:** it adds `levee_credential_lead`, read by the
  runtime role through `levee_credential_leads()` and `levee_credential_leads_unlisted()` (granted by Levee's grants),
  `levee_registered_client.adopted`, which a row from before takes from 0.14.0's spelling of a client Levee made, and
  `levee_api_key.lead`, the lead a key was issued under, `lvk_` for a row from before. `levee_api_key_issue` and
  `levee_api_key_resolve` take the lead (0.14.0's signatures are dropped: a 0.14 process doesn't run beside 0.15).
- **The leads the upgrade's rows were made under are kept by the owner:** 0.14 issued registered clients under `lvs_`
  and API keys under `lvk_`, which the upgrade lists nowhere; the owner's leads keep them retired behind the app's own,
  `RegisteredClients = new("acme_", "lvs_")`, `ApiKeys = new("acmek_", "lvk_")`, and the Host declares the same. A Host
  doesn't start on a database holding a client, or a live key, under a lead it doesn't list, naming each and the write
  that keeps it ([deploying](docs/deploying.md#from-014-to-015)).
- **A registered client's secret carries its lead too**, so a secret scanner matches the secret, not only the public id.
- **An adopted client's id may start with `lv` and a letter again**; it may not start with a lead of the app's, of any kind.
- **`MapLeveeOperations` and `MapLeveeHealth` take no path:** a Host that passed one sets it where it composes its
  operations, `AddLeveeOperations(configuration, o => o.Paths.Operations = "/<your-path>")`; `MapLeveeHealth("/x")`, which
  mapped `/x/live` and `/x/ready`, is `o.Paths.Live = "/x/live"; o.Paths.Ready = "/x/ready"`. A Host that passed none
  answers where it did.
- **A web finds Levee.Identity's guest and session endpoints in its discovery**, so a web and its provider are upgraded
  together; a provider that names none keeps no sessions for the web, as one from before 0.15.
- **`LeveeClient` sends beneath its `BaseAddress`, path and all:** a client whose base address has a path
  (`https://example.com/api`) reached `/ops` at the site's root before and reaches `/api/ops` now.
- **`LeveeDeviceSignIn` takes the provider's address, not an `HttpClient`:** `new LeveeDeviceSignIn(new Uri("https://<your-host>/"),
  "<your-device-client>")`, disposed once done; its transport is its own, never a handler of the caller's, and a device
  behind a proxy names it, the third argument (`IWebProxy`). It asks the provider's discovery for its endpoints there, sends nothing to a document naming another
  issuer or to an endpoint outside the provider's mount, and follows no redirect: a refresh token goes to the provider alone.
- **A third-party resource's metadata is named at the site's root** (RFC 9728), `/.well-known/oauth-protected-resource`
  then the resource's whole path; for a provider at its site's root, as before.
- **A web over a session store of its own declares that its provider ends what a revoked refresh token rotated into:**
  `AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true)`, once its revocation endpoint is
  confirmed to end a token's family (RFC 9700 §4.14.2), or it never rotates one; without it the web refuses to start. A web
  over Levee.Identity changes nothing.
- **The provider's own cookie is no longer renewed:** a person's sign-in at the provider lasts its cookie's lifetime (14 days
  unless the app sets Identity's application cookie otherwise), however often its pages are used.
- **0.14 and 0.15 don't run side by side:** a 0.14 process proves a table's isolation again as it works (a sealed row's
  handover, an inbound root, an OAuth grant) and refuses the policy the upgrade writes. Drain and stop every 0.14 Host and
  worker on the database, run the Tool (the migration with `UpgradeLeveeSchema()`, then the grants), then start 0.15
  ([From 0.14 to 0.15](docs/deploying.md#from-014-to-015)).
- **Levee's schema is upgraded, as the owner, before a Host starts:** `migrationBuilder.UpgradeLeveeSchema()` in a
  migration (`LeveeSchema.Upgrade`), then Levee's grants again. It moves each isolation policy an earlier installer
  wrote on the app's tables to the key compared exactly, maps each partition's parent again where the mapping kept another
  spelling, and moves every kept read on; an integer's policy keyed through another integer type (`columnType: "bigint"`
  on an `integer` column) moves too. Until it runs, a Host doesn't start; a policy under Levee's name it leaves (written by
  hand, or changed since) is named at start, and the installer again in a migration takes its place. One keyed by a column
  of no key's type (a `numeric`, a `citext`) is left as it was, and named at start with the migration that moves it: its
  policy dropped, the column altered to a key's type that keeps each owner one value (`bigint` where every value is a
  whole number, `text` in one spelling per owner otherwise; a parent's with the parent mapping's column, then
  `EnableScopeParents` again), then the installer.
- **Every key is compared exactly, as its column's own text:** an app that keyed a uuid table by a Guid spelled upper
  case or in braces, an integer's by `01`, or text under a case-insensitive collation by another case, now reads and
  writes none of those rows. A key is the column's spelling: `Guid.ToString()`, an integer's digits, text as stored.
- **`EnableScopeIsolation`, `EnableScopePartitionIsolation`, `EnableScopePartitionReadOnly`, `EnableScopeParentIsolation`
  and their `LeveeSchema` methods take no column type:** drop the third argument (`"uuid"`); a schema of Levee's own is
  named, `schema: "billing"` ([LEVEE189](docs/rules.md#levee189-an-isolations-schema-is-named)). `dotnet levee db isolate`
  refuses `--type`. A key column of another type than text, varchar, uuid, smallint, integer or bigint is refused.
- **A child's and its root's scope column under a nondeterministic collation is refused**, by `HoldChildToRoot` and at
  start: alter it to a deterministic one (`collate "default"`). A child's key that compares the scope by an operator class
  of the app's is refused at start: rebuild the index it rests on with the column's own, then each key resting on it as it was.
- **Founding judges a partition by its key as spelled:** a partition `01` is no longer taken by rows or a parent of `1`'s.
- **`levee_partition_key` is gone:** a Tool that looked a partition's parent up through it (a first member's seed)
  compares the mapping with the partition as spelled, `where partition = $1`.
- **The one `Test` role is split, and refused (LEVEE001):** set the app's test project to `<LeveeRole>PipelineTest</LeveeRole>`
  (its operations sent through the `Dispatcher` on Postgres), move tests of pure code into a project of their own,
  `<LeveeRole>UnitTest</LeveeRole>`, which may reference nothing that reaches a container, a database, the Host or a browser
  (LEVEE193), and a web's tests into `<LeveeRole>BrowserTest</LeveeRole>`, which `dotnet levee generate web`, `form`, `action`
  and `live` make when an app has none. A PipelineTest project is held to what the catalog declares (LEVEE127) whether it
  references `Levee.Testing` or not. A pipeline fixture that's a collection's stays one; making it the run's
  (`[assembly: AssemblyFixture(typeof(PipelineFixture))]`, no `[Collection]` on the classes) runs the classes in parallel
  ([three test projects](docs/testing.md#three-test-projects)).
- **An endpoint of the app's own mapped at the very path one of Levee's answers refuses the start:** its route a literal
  path (no parameter, no constraint), the same as Levee's ignoring case, as routing compares literals, on a method both
  take or on every method (a `GET /sign-in` or a `Map("/sign-in", ...)` beside `MapLeveeSignIn()`, a `POST /ops/<an
  operation's name>`, a probe's path, a provider page's); or at a path Levee answers on every method whatever the app maps
  (OpenIddict's `/connect/*`, the discovery documents, an OpenID Connect callback), or beneath a prefix it answers whole (a
  web's built assets, `/dist`; a tenant's schemes' callbacks), where it started and failed on its first request (or never
  ran). The message names the setting that moves Levee's (`o.Paths.SignIn`, `o.Paths.Live`, `o.Paths.Assets`, ...), or
  says to move the app's where the path is a specification's. A Levee call is held to the endpoints of the builder it maps
  on: one mapped in a group, to that group's, each at its path beneath the group's prefix. Nothing else is checked: a route
  of the app's with a parameter, a constraint, a catch-all or a complex segment, anything in a group whose prefix has one
  or that holds its endpoints to a host, an endpoint held to a host (the app's or Levee's), one on another method, or one
  in another branch's `UseEndpoints` is left to routing and starts.
- **A Levee call that maps in a host composing none of what it maps is refused as it maps:** `MapLeveeHealth()` or
  `MapLeveeOperations()` with no `AddLeveeOperations`, `MapLeveeSignIn()` with no `AddLeveeSignIn`, the message naming the
  registration, so every path Levee maps is held apart from the app's endpoints as the Host starts.
- **`LeveeDeviceSignIn` takes no handler:** its third argument is the proxy a device reaches the provider through
  (`IWebProxy`), its transport its own, since a handler of the caller's that follows redirects can't be told from one that
  doesn't. A device that passed one for a proxy passes the proxy.
- **A web's built assets are served at `o.Paths.Assets`** (`/dist` unless moved), and Vite at `o.Paths.DevelopmentAssets`
  (`/_vite`) in Development: an app that serves `/dist` itself moves Levee's, `AddLeveeWeb(o => o.Paths.Assets = "/static/web")`.
  The build is still written to `wwwroot/dist`.
- **A guest's merge 0.14 decided and didn't finish refuses the upgrade:** `LeveeIdentitySetup.CheckUpgradeAsync`, first in
  the Tool, and the Identity store's migration `GuestMoves` raise, naming each guest, while one is decided and unfinished
  (`member` set, `promoted_at` and `deleted_at` not), since 0.15 finishes none and only 0.14's finisher knows what its send
  did. Run 0.14 until its sweep has finished them, then deploy again; one 0.14 logged at Error as too old to send is an
  operator's to settle under 0.14 first ([Deploying](docs/deploying.md#from-014-to-015)).
- **Schema:** Identity gains `identity.levee_guest_moves` and `levee_guests.revision` (migration `GuestMoves`); the unique
  index `levee_guests_pending_proof` goes.
- **`Guests(...)`'s operation is one transaction:** declared with `Effects.External` it's refused at start (enqueue a job
  from it instead, which commits with it), and a write its handler sends while it moves a guest is refused (make the
  change through its own ports). Its outcome is the claim it commits, so a move is never left for an operator: one whose
  send failed is sent again by the sweep however long ago it began.
- **Nothing waits on a guest's move any more:** a sign-out or a revocation ends the guest's session at once, where they
  answered `temporarily_unavailable` (or `guest_pending` at `connect/guest/end`) while a merge was decided;
  `guest_stranded` and `guest_pending` are gone. A guest's tokens wait while its move is under way (its refresh answers
  `temporarily_unavailable`, an access token is refused), so a write it starts after the move began is refused.
- **A browser's first guest is claimed per browser, not per form:** two first forms at once make one guest, the second
  answered `guest.unavailable` and its retry that guest, where each made its own; a form sent before the browser had its
  guest's cookie is told to try again, never given a second. `SignInAsGuestAsync` takes only a form posted with the
  antiforgery token its browser's cookie holds: a request the check exempts (`DisableAntiforgery()`), refused, or never
  made (no validation, no token) starts no guest (`guest.key_missing`).
- **`IWebSessionStore` gains `RevokingAsync`:** a store of the app's own lists the keys of its unexpired records last written
  with `WebSessionRecord.Revoking`, which every replica asks again until the provider acknowledges each sign-out's
  revocation, whether or not the browser comes back. A store keeps such a record until its expiry, as any other (the web
  sets it far ahead while it holds a token).
- **A guest is moved only by its web's sign-in** ([decision](docs/decisions/a-guest-moved-only-by-its-webs-sign-in.md)):
  the web's merge (`connect/guest/merge`) after its authorization and code exchange. Every other sign-in (the provider's
  own pages, a third party's consent, a device's approval, a native app's) signs the person in as themselves and leaves the
  guest as it was. A device's page asks a guest's cookie to sign in first.
- **Guest links and native handoff are gone:** `LeveeSignIn.GuestLinkPath` (`/_levee/guest/link`) is removed from the
  public API, with the provider's `Identity/Account/Guest`, `GuestReturn` and `GuestHandoff` pages, `GuestReturn.js` and
  `connect/guest/proof`; remove links to them. A native app's guest stays its own: its person signs in through the system
  browser without it. `/_levee/guest?resume=1`, which a web's failure page once linked, is mapped by nothing: Levee has no
  path of its own, so a link to it is answered as any unknown path of the app's. The provider writes no cookie for a guest it starts for a web (`SignInAsGuest`): the web's session holds it.
- **Run `LeveeIdentitySetup.CheckUpgradeAsync(owner, ct)` first in the Tool,** before the app's own migrations: it refuses
  an upgrade this release can't finish (a guest's merge 0.14 decided and didn't finish) while every schema is still the
  running release's, so that release can go on running. A fresh install passes
  ([Deploying](docs/deploying.md#from-014-to-015)).
- **Schema:** migration `GuestMoves` drops `levee_guests.handoff_hash`, `.handoff_client`, `.handoff_authorization`,
  `.handoff_until`, `.return_key`, `.return_hash`, `.return_client`, `.return_url` and `.keeps`: a guest's link and a
  native app's handoff proof 0.14 issued end with the upgrade, and a provider cookie a handoff wrote signs no one in.
- **A code is spent once:** its flow ends as it's redeemed, and the same code entered again (a lost answer's retry) is
  answered as no live code; send a new one.
- **A web's session is kept in a session store, the browser holding a credential for it:** a cookie per session,
  `.Levee.Session.<app>.<label>`, written once as the session begins; the ticket and its refresh token's rotation are the
  store's, and every update to them (a renewal, a sign-out, `LeveeSignIn.SignOut`, the end of a session whose refresh was
  refused, a sign-in over it) is conditional on the session the request read. A response the browser receives late no
  longer writes over or deletes a later session: a second tab's sign-out of a guest, delivered after the browser started
  another guest, ends nothing of it, and a renewal delivered late writes nothing
  ([a web's session kept behind a credential](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **A web over Levee.Identity keeps its sessions there, with nothing configured.** Identity's schema gains
  `identity.levee_web_sessions` and `identity.levee_web_refreshes` (the Identity store's migration `WebSessions`, applied as
  its other migrations are): upgrade and migrate the Host before its webs. Each signed-in request reads its session from the
  Host's provider, the web's client authenticated, and is refused 503 `session.unavailable`, its credential kept, while the
  provider can't be asked, even a page that calls the platform for nothing.
- **A web over another provider registers its session store** before it signs anyone in:
  `builder.Services.AddSingleton<IWebSessionStore, YourStore>()`, over anything its replicas share with an atomic
  compare-and-swap. Without one its sign-ins fail, logged at Error with the fix. There a refresh token goes to the provider
  from one replica at a time, and one whose answer may have been lost is never sent again: the session holds while its
  access token does, then ends.
- **A browser's 0.14 session isn't carried: it signs in again,** through the provider (which asks nothing where its own
  sign-in still holds). Its whole cookie (`.Levee.SignIn.<app>`) is
  no one's, deleted at its first request; keep a proxy's raised header limit ([Deploying](docs/deploying.md#every-replica))
  for at least a session's lifetime after the upgrade, so that request reaches the web (a browser left open longer, its
  0.14 cookie still sent, recovers by clearing the site's cookies once the limit is lowered). Every replica
  of a web runs this release.
- **A refused refresh is asked once,** where it was asked again a moment later: Levee.Identity answers a web's refresh
  token presented again for its session alike, so two replicas at once keep one session, and over another provider one
  replica at a time sends it.
- **A form that starts a guest carries a key:** render `<GuestKey />` inside a plain form that posts to the endpoint calling
  `SignInAsGuestAsync`, beside `<AntiforgeryToken />` (an `HxForm` carries one already). A start without one is refused 400
  `guest.key_missing`, logged at Error with the fix, and nothing is made; so is one with no antiforgery cookie (an endpoint
  with `DisableAntiforgery()`), which the key is tied to. The form sent again from the same browser after its answer was
  lost is the guest it made again, never a second guest; send the guest's first write under the same key
  (`GuestKey.Field`) to make it once too.
- **A browser holding a session that isn't live gets its guest on the second try:** once it signed out, or its session
  ended, in this browser session, its next guest start answers `guest.unavailable` with a credential reserved for the
  guest; the form sent again makes the guest in it. A sign-in's answer the browser receives late (or never) no longer
  takes a guest's work, or signs a signed-out guest back in: the late session is retired.
- **The provider's front-channel sign-out of a person signs the browser out** (no one from then) where it was answered as a
  session that ended, sending the next page to sign in again.
- **A sign-in's callback writes only over the session its challenge began from:** one that comes back to a browser
  holding another session since (another tab's sign-in, a sign-out, another guest), a person's included, writes nothing,
  its page offering to try again.
- **Oxbow 1.1.0:** `Levee.Oxbow` and `Levee.Testing` take it; an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or
  `Oxbow.DataProtection` (an inbound source's sealed args, [Inbound](docs/inbound.md)) pins 1.1.0.
- **The queue's readiness answers Unhealthy until this process's producers are fetching, and from the moment the Host
  starts stopping:** a rollout waits for a new replica's queue as it waits for its roles, and a stopping replica leaves
  rotation as it stops.
- **A web's guest is merged only once the app's decision (`Decides`) admits the person to that web:** the provider asks it
  at the authorization and at the code exchange, before any merge, so a decision that admits only members refuses a
  first-time person who carries a guest, the guest and its work kept. Admit a first-time person where the guest's work
  should become theirs.
- **A guest is merged into an account of its own, never promoted in place:** a person signing up while their web holds a
  guest gets the account that sign-up makes, and `Guests(...)`'s operation is sent with a `Member` that isn't the guest's
  `Partition`, where the guest's subject became the person's; a handler that moves the work to the member already takes both.
- **A code 0.14 sent, or a password registration it began, starts over:** a code's flow 0.14 sealed opens as none (a code it
  sent, a password registration it began on a guest) and a credential it attached to a guest signs no one in; a guest's
  merge it decided and didn't finish refuses the upgrade until 0.14 finishes it. What it finished stays: a guest it promoted
  in place is the person's ([a 0.14 session signs in again](docs/decisions/a-0-14-session-signs-in-again.md)). Every 0.14
  process is stopped before the upgrade ([Deploying](docs/deploying.md#from-014-to-015)).
- **A web's session whose access token expired while the provider couldn't refresh it is kept,** where it was ended and its
  cookie cleared: the provider out of reach, failing, or asking to be asked again (a guest's move under way), the request
  is refused 503 `session.unavailable` (a page of the web's own, htmx the problem, a live page's recheck an empty 503) and
  the next request asks again, until the session's own end; the web's sign-in path still starts a sign-in. An app that
  read a 401 there as "sign in again" reads 503 as "try again".
- **An identity login held under 4 connections is refused at start with guests declared,** as it was with third-party
  clients: sign-in's sweep holds a connection for its run while it takes another, as a consent holds one for its turn while
  it takes another. Raise `Postgres:Logins:<identity>:MaxConnections` to 4 or more where a ceiling is set.
- **An ended session's provider cookie is rejected without being deleted:** a request sent before a later sign-in wrote
  over it can't clear that sign-in.
- **A web's refresh answered only after the token it brings has expired keeps the session** (503 `session.unavailable`,
  the answer's refresh token kept for the next request), where it ended it. The web's sign-in path answers the same there.
- **A web's merge whose guest's session ended first answers `guest_ended`** (the web's refused page), and a web's sign-out
  over a store of the app's own ends its guest's session at the provider (`connect/guest/end`, any confidential web) before
  clearing its cookie: an unreachable provider leaves the browser as it is.
- **A web's sign-in over the provider's guest it holds merges that guest,** as it does a guest it made: the challenge asks
  a fresh login (`prompt=login`), where a person the provider already had signed in went on without asking, and the
  callback asks `connect/guest/merge` with the guest's token. `connect/guest/merge` takes any confidential web for a
  provider's guest it proves by its token; a guest a web started still needs the web registered for guests. A sign-in
  begun with no one that comes back to a guest held since (another tab's), a guest's start included, writes nothing and
  offers a try that merges it. **Upgrade every Identity replica before the webs:** an earlier Identity answers a provider's
  guest's merge `guest_gone`, and the web signs the person in without it, as it did before.
- **A web's refresh refused for its own credentials (`invalid_client`, a secret rolled on one replica first) keeps the
  session,** as a provider out of reach does (503 `session.unavailable` past the access token's expiry), logged at Error,
  where it ended the session and cleared its cookie, a guest's only credential; it goes on once the credentials hold.
- **A 0.14 migration that isolated a `numeric` column moves its installer:** dropping its type argument (LEVEE189) left a
  migration a new database can't replay, its installer refusing the column before the later migration the Host's start
  names moves it. That call comes out of the earlier migration (and a parent mapping's `EnableScopeParents` with it), and
  the later one makes it after the column moves (a mapping's column and every table that reads it before any installer,
  `EnableScopeParents` once): Levee's policy dropped if it's there (`drop policy if exists`), the
  column to `bigint` where every owner is a whole number in its range, else `text`, then the installer
  ([deploying](docs/deploying.md#from-014-to-015)). The upgraded database is unchanged by the edit.
- **A web's return address that isn't its own is its root, never a 400:** the web's sign-in (`/sign-in`, `o.Paths.SignIn`),
  a guest's start (`/guest`, `o.Paths.Guest`), `LeveeSignIn.SignInAsGuest` and `LeveeSignIn.SignOut` send a `returnUrl` that
  isn't a root-relative path of the web's own to the web's root (`/`, or its mount's, `/app/`), as the provider's pages do; an endpoint's sign-out given one now
  signs out ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).

### Levee
- **`CredentialLeads` and `CredentialLead(current, params retired)`, declared with `LeveeOptions.CredentialLeads(...)`:**
  each kind's lead issued, and those it retired, still read; each 3 to 16 of `a-z`, `0-9` and `_`, a letter first and
  `_` last, none another's or the start of another's, refused as the Host composes otherwise.
- **`LeveeOptions.Paths`** (`LeveePaths`): where a Host answers its operations (`/ops`) and its probes (`/health/live`,
  `/health/ready`), each the app's to move.
- **The brief's shapes trimmed in 0.14.0 to fit are whole again:** a quota's, an inbound source's, a feed's, a write held
  to a root it read, a module's.
- **What a Host composes is checked again once it has started:** each call that maps adds its check, whatever builder it's
  given (a group's, conventional `UseEndpoints`), run by the unit of work's package, a web's or sign-in's before the Host is
  taken as started, so the start fails even where a pipeline's error would be a page (`CaptureStartupErrors`).
- **`LeveeErrors.GuestKeyMissing` (`guest.key_missing`, 400):** a guest start whose request carries no form key.
- **A guest's write admitted before its move is ordered against it:** a guest's write takes a shared transaction advisory lock
  on the guest in the app's database and its standing is read again once it holds it; the move's operation takes it
  exclusively. So a write commits before the move reads the guest's work, or it's refused (`unauthenticated`), even under a
  `Guests(...)` operation that moves the records present when it runs. A write a guest's handler sends goes in its sender's turn, and the sender ends only once it has, so none outlives the lock it went under.
- **`LeveeErrors.SessionUnavailable` (`session.unavailable`, 503):** a web's request refused while its session's expired
  token couldn't be refreshed, the session kept.
- **The Fix of a Host with no leads, or issuing a kind with none, names the one declaration and who writes it:** the Tool,
  from that declaration, or a migration of its own where the app's migrations write them instead.

### Levee.EntityFrameworkCore
- **`LeveeSchema.CredentialLeads(leads)`:** the owner's write of the app's leads, refused where it drops a lead a client
  was made under (revoked or not; keep it retired) or a live key was issued under, or takes one an adopted client's id
  starts with. A client is registered, and a key issued, under the database's issued lead alone, and a client's tokens'
  subject is read from its row, never its id's spelling.
- **The owner's write of any schema's leads, `LeveeSchema.Create`/`Upgrade` and `LeveeOwner.AdoptClientAsync` take one
  database-wide lock first**, so an adoption and a schema's first leads, each in flight, wait for each other rather than
  both committing what either alone would refuse. `Create` and `Upgrade` take it in a DO block, so an app's migrations
  still apply as EF's idempotent script (`dotnet ef migrations script --idempotent`), over a fresh database or an earlier
  deploy's, and again.
- **A Host checks the database's leads as it starts**, refusing with the migration that writes its own, and refusing a
  database holding a client or a live key under a lead it doesn't list.
- **A scope key compared exactly in every isolation:** one scope's, a partition's, a partition's read-only rows and a
  parent's, installed or declared, compare the key with the owner column's own text under `"C"`, so two spellings of one
  value never reach the same rows. Each installer takes the place of Levee's own policies on its table and moves kept reads
  on. The start refuses a policy under Levee's name that compares less exactly, two installers' policies on one table, a write
  policy whose read is gone, a key column of no key's type (with the migration that moves it), a child keyed to its root
  over a scope column a nondeterministic collation or an equality of the app's own compares, and a schema from before this
  release; the inbound roots' and OAuth
  grants' proofs of a table's policy recognise the exact predicate alone.
- **`[ModuleModel]` is briefed again:** a module's tables in the app's one context, applied by `modelBuilder.MapModules()`.
  The owner's, a data source's and a parent's isolation shapes are whole again.
- **The start's Fix for leads that differ from the database's names the Tool's write**, from the declaration the Host
  composes with and never a copy of its own, which put the old leads back on every run and looped the Fix; so does the
  Fix for leads it doesn't list.
- **The start's Fix for a key column of no key's type** drops Levee's policy if it's there and moves the installer's call
  out of the migration that made the column, so a new database replays every migration.

### Levee.Oxbow
- **The queue's readiness judged from Oxbow's own status** (`IOxbowProcessor`): a producer of this process stopped or
  faulted is Unhealthy at once, even while another replica keeps the queue's row fresh, the fault carried on the
  check's result; the queue's leader is Degraded while Oxbow finds none holding its lease past a handoff, and a healthy
  follower reads it present ([Oxbow's status](https://github.com/rkingon/Oxbow/blob/main/docs/observability.md#status)). No timing of Oxbow's (its refresh, its lease) is pinned in Levee.

### Levee.AspNetCore
- **An API key is read under the lead it was issued under alone**, issued or retired, its row found by its public id and
  that lead: presented under another lead the app lists, it's no key, and a stream's recheck reads it the same way.
- **`MapLeveeOperations` and `MapLeveeHealth` read `o.Paths`,** each refused as it maps when it isn't a path of the Host's
  own or would answer another's requests, the message naming the override.
- **The development sign-in's and an external provider's shapes are whole again** in the brief.
- **`MapLeveeOperations` and `MapLeveeHealth` refuse an endpoint of the app's mapped at their very path**, beneath a
  group's prefix where they're mapped in one (a probe's, the catalog's, an operation's by its name), on a method both take.
- **Two of the Host's paths that meet are refused with the Fix on the one the app moved** (`o.Paths.Ready = "/health/live"`
  names `o.Paths.Ready`), where it named whichever it met first.

### Levee.Identity
- **A client a third party registers at `connect/register` is named under the app's lead.**
- **`LeveeIdentityOptions.Paths`** (`LeveeIdentityPaths`): each endpoint (OpenIddict's `/connect/*` by default), the
  sign-in pages (`Account`, `/Identity/Account`, and `Pages` one at a time), the signing keys and a tenant's schemes'
  callbacks, each the app's to move, refused as the Host composes when it isn't one of its own or meets another's,
  the Host's operations and probes among them.
- **Mounted under a path by a proxy**, every URL the provider writes is beneath it: its discovery, its issuer, a
  resource's metadata, its redirects and cookies; a return address outside the mount goes to the mount's root. An issuer
  may name a path (`https://example.com/auth`) with third-party clients, and RFC 8414's and RFC 9728's documents are
  answered at the site's root as a proxy forwards them.
- **Discovery names Levee's own endpoints** (`levee_guest_merge_endpoint`, `levee_guest_end_endpoint`,
  `levee_web_session_endpoint`, `levee_web_session_write_endpoint`).
- **The check of a person's provider cookie against their security stamp writes no cookie:** a stale one signs no one in and is
  left, where Identity's validator deleted it, and a good one isn't renewed. Either write, answered after another tab's
  sign-in, deleted that sign-in's cookie or wrote the older one back over it.
- **A tenant's provider's client secret is briefed again** (`AddLeveeSchemeSecrets`), and a first sign-in it provisions
  and the Tool's setup whole again.
- **Two of the provider's paths that meet, or one beside the Host's, are refused with the Fix on the one the app moved**
  (`o.Paths.Token = "/connect/authorize"` names `o.Paths.Token`, `o.Paths.Keys = "/health/live"` names `o.Paths.Keys` on
  `AddLeveeIdentity`).
- **The provider's endpoints, pages and documents are held apart from the app's endpoints mapped at the same literal path
  as the Host starts:** OpenIddict's, the specifications' documents (a protected resource's by its path), a tenant's
  schemes' callbacks (every path beneath them), and each sign-in page (an app's own page at a page's area path is that page,
  never a clash).
- **A guest's work moves once, at the end of its web's sign-in**
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)): the web's merge, after the provider's
  authorization and the code exchange admitted the person; never decided before, never undone. Its outcome is the app's
  claim, committed in the operation's transaction, and a refusal burns the claim, so the merge, its retry and the sweep all
  read the same answer. A guest the web's sign-in moved is answered to its member alone (`guest_moved` to anyone else); one
  removed before its move began is answered `guest_gone` to every retry alike.
- **A web's sign-out over Levee.Identity's store ends the sign-in it clears with its own write:** every token of it refused
  from then, a rotation the web never received included, and a refresh's answer kept for replay isn't given again.
- **`LeveeIdentitySetup.CheckUpgradeAsync`:** the owner's check before anything is migrated.
- **A move begins only while its web is registered to take it,** its client's row read as it begins and held until it has:
  a web removed or changed meanwhile is answered `invalid_client`, the move consuming nothing, so a retry once it's
  registered again goes on.
- **A guest's provider cookie (one 0.14 wrote) is never renewed,** so no answer a guest's request got late writes the guest
  back over a person's sign-in.
- **The link-confirmation redirect, and the code's and pending login's cookies, carry the provider's path base,** so a
  provider mounted under a path (`/auth`) keeps them.
- **`connect/web/session` and `connect/web/session/write`:** a confidential client's sessions, each under a key of its
  own, written only over the version read; its secret checked against the registration as it is on every call.
- **A web's refresh naming its session (`levee_session`) is answered alike** however often its refresh token is presented,
  the redemption and its answer committed together in the session's turn; one two refreshes behind is answered
  `levee_session_moved`, revoking nothing.
- **Removing a login or a passkey, or setting, resetting or changing the password, keeps the browser that made the
  change signed in:** removing a login on the Logins page moved the account's stamp and the next page signed that very
  browser out. Removing a passkey on the Passkeys page now moves the stamp too, so it ends the account's other sign-ins
  as removing a login does. Each of these now writes the browser's sign-in again, the same one (its `sid`, when and how
  it was proved, its lifetime, every claim it carried), the stamp alone new, while every other sign-in of the account
  ends. The change is made only while the account's stamp is still the one the request's cookie carried: one another
  browser outdated meanwhile changes nothing and shows its page again ("This page expired"); a sign-in found signed out
  in another tab isn't written back. The Password page's cookie, written again before, now keeps how the sign-in was
  proved (its authentication method claim) and is held to the same rules. Removing a login or passkey the account no
  longer holds moves nothing ([decision](docs/decisions/a-change-to-how-an-account-signs-in-keeps-its-browser.md)).
- **Webs' refreshes at once no longer exhaust the identity login's pool:** a web's refresh holds a connection in its
  session's turn while its checks take another, as the sweep, a consent's turn and a way in removed under its lock do; each
  is now admitted before it takes the first, one fewer at once than sign-in's pool, so at a ceiling's least
  (`Postgres:Logins:identity:MaxConnections=3`) they take turns instead of all waiting until Npgsql's timeout.
- **A web's session read is one statement:** the web's client registration and its session together, the session only
  beside the stored secret the client's was last found to match; a secret rotated or a client removed is still refused at
  once on every replica.
- **A web's session read, and a refresh answered as before, dispose their reader once:** a replica that hadn't yet checked
  a web's secret could, under concurrent reads, consume another request's reader on the pooled connection it had let go,
  failing that request (a web answered `session.unavailable` or `guest.unavailable` until it asked again).
- **A Host whose identity pool holds one connection is refused at start,** however its size was set (a data source
  registered in the default's place, a builder's `MaxPoolSize`, no ceiling): a web's refresh holds one connection in its
  session's turn while its checks take another, so every refresh waited out Npgsql's timeout and failed. Fix: a Maximum Pool
  Size of 2 or more.
- **A person's proof is bound to the authorization it was made for:** the provider's pages return to the authorization request
  with a proof of the sign-in made there (`levee_proved`: who, which sign-in, and the request's parameters, protected), a request
  that asked `prompt=login`, or whose way back brings a proof, goes on only for it, never for whichever cookie the browser
  presents by then, and an external login's callback signs in only for the challenge that started it (two at once for the same
  return included). A guest's merge takes only a person's token proved so.
- **A merge whose answer was lost is recovered by the person it moved the work to:** the web's done move is read before the
  guest's row, which the cleanup forgets, and again before any answer that the guest is gone; any other person is answered
  `guest_moved`. A settled move is kept at least a day from when it settled, whatever `GuestLifetime` is.
- **A sign-out under a guest's provider cookie an earlier release wrote ends its sign-in and leaves the cookie:** the
  provider's Logout page and a matched `connect/endsession` delete the shared application cookie only for a person's, so
  a guest's sign-out answered after a person signed in on that browser no longer signs them out.
- **A guest kept when its sign-in is refused:** its work moves at the very end of its web's sign-in, once the provider and
  the app's decision have admitted the person ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)); a
  refused or failed sign-in leaves the guest's session, tokens and work as they were, nothing attached to it and nothing
  decided.
- **A web's merge takes the provider's guest the web holds** (`connect/guest/merge`, proved by the guest's token issued to
  that web, any confidential web).
- **A guest's promotion runs in the guest's partition as its operation is read back from its wire,** refused before its
  handler where that names another.
- **A passkey's sign-in Identity didn't keep (its count and state) signs no one in.**
- **A return address held to what the browser reads as this site's:** a control character (a tab, a newline), `/\` or
  `~/` goes home, `/`, where the external login's confirmation answered 500
  ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).
- **A guest's session ends at once:** a sign-out, a revocation or a web's sign-out through `connect/guest/end` ends it, and
  a move begins only over a session not ended. The password page refuses a guest.
- **A sign-in page's form whose token no longer holds is its page again, never a blank 400:** posted after another tab
  signed in or out (or with the browser's antiforgery cookie gone), it's answered 303 to the page it was on (Login,
  Register, a code's own flow, each under the Host's path base and wherever `o.Paths.Pages` moved it), its return kept and
  a fresh token, the layout saying "This page expired. Please try again."; sent again, it goes on. A passkey's options asked
  with one are answered 400 "This page expired. Reload it and try again.", which the page's script shows
  ([decision](docs/decisions/a-stale-sign-in-form-is-its-page-again.md)).
- **A passkey offered after registering goes on to the client:** the account made by a code from the registration page
  was offered no passkey (`add=1` never read as the page's flag), and the authorization it went on to wasn't bound to that
  sign-in, so a web carrying a guest asked the person to sign in again and its guest's work didn't move. The offer and its
  "Not now" now go on to that authorization, proved for that sign-in alone, and the offer itself is that sign-in's: once
  another account signs in on the browser, the page says it was for an earlier sign-in and goes on to sign in again,
  adding no passkey to either.

### Levee.Client
- **`LeveeClient` sends beneath its base address's path, and `LeveeDeviceSignIn` finds its endpoints by discovery,** so a
  platform mounted under a path, its endpoints moved, is reached as it's addressed.
- **A `LeveeClientOptions.Prefix` written without its leading `/` (`"ops"`, as 0.14 took it) is read beneath the base
  address**, as `"/ops"` is; one that leaves it (`../ops`, another origin) is still refused.
- **A send as no one takes no form key:** `SendAsync` asks whether the call goes as no one before it takes a post's form
  key, so a write sent anonymously before the post starts its guest neither numbers that key nor is refused for a key that
  isn't one; the guest's write after it goes under the key itself.

### Levee.Web
- **`LeveeWebOptions.Paths` (`LeveeWebPaths`) and `LeveeWebOptions.Pages` (`LeveeWebPages`):** the web's paths (plain
  defaults, each overridable) and pages, in the one block that composes it; `MapLeveeSignIn`, `MapLeveeDevelopmentSignIn`
  and `MapLeveeWeb` refuse to start without the pages they answer with, a path that isn't a literal one of the web's own,
  or one already answered, and a sign-in registered and never mapped is refused too
  ([startup checks](docs/reference/startup-checks.md#webs)).
- **`LeveePage<TState>`, `SignOutState`, `SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`,
  `PostTarget` and `<PostForm>`:** a page Levee's sign-in answers with is the app's component, given its links, trace id and
  each form's action and antiforgery token. A page of links alone never replaces the browser's antiforgery cookie.
- **The sign-in's and sign-out's same-site steps show nothing:** a refresh to the web's own path; a sign-out step that didn't
  hold is the app's sign-out page offering it as a link.
- **Under a mount, every URL a web writes is beneath it:** a region's, a form's and a button's fragment, a live page's
  stream, a write's refresh, a picture's and a page's built assets; a build's stylesheets and chunks load beside it. A
  mount left in the path for the app's own `UsePathBase` serves the build there too, before any page or middleware.
- **The provider's guest and session endpoints are read from its discovery,** wherever it put them.
- **`LeveeSignInOptions.ProviderRevokesRotatedTokens`:** required over a store of the web's own. A refresh's claim keeps its
  record listed for every replica's revoker; a claim no one published (its replica stopped, its answer lost) has the token it
  refreshed revoked, with or without the browser, and so does a session that ends while its refresh is claimed. A successor
  answered after another replica took its claim as abandoned is never published, and is revoked too
  ([decision](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **A token to revoke is forgotten only once the provider acknowledges it:** a provider whose discovery names no revocation
  endpoint keeps it, logged at Error, where it was dropped unasked.
- **A record a replica can't open yet is written over by no sign-out:** one whose key ring isn't refreshed refuses the
  sign-out (`session.unavailable`), as it does a sign-in over a record holding tokens to revoke, where it wrote a fresh record
  over it and dropped what it held; an unpresented successor it can't open is no longer read as ended.
- **A guest's sign-out never goes to the provider's sign-out:** no guest holds a sign-in in the browser there, so a person
  signed in at the provider since is left signed in and asked nothing; one the provider started went there too.
- **A sign-in refused because the browser's work went to whoever signed in before (`guest_moved`) names both ways on:** finish
  signing in as them, or sign out, from `GET /sign-out` (`o.Paths.SignOut`), a page of the web's whose form posts the sign-out (one same-site
  step first where the browser's antiforgery cookie didn't come, so it's never replaced). The page a form or a guest's start
  is answered while such a sign-in is outstanding offers the sign-out too. `POST /sign-out` is anonymous-allowed, so an
  app's fallback authorization policy never sends a browser that's no one back into the refused sign-in.
- **`LeveeSignIn`'s shape is whole again** in the brief.
- **`LeveeWebPaths.Assets` and `LeveeWebPaths.DevelopmentAssets`:** where the build and Vite are served, each the app's to
  move, validated as the web's other paths, only the one this environment serves claimed.
- **A return address leaves the web's mount by no spelling:** the mount is compared as the proxy forwarded it, by case
  (`/App/orders` under `/app` is the web's root), and the address goes on written from what it decodes to (`/%61pp/orders`
  is `/app/orders`), for a `returnUrl`, a form's `Referer`, htmx's `HX-Current-URL` and a sign-in's "Try again".
- **The web's sign-in refuses an endpoint of the app's mapped at its paths or OpenID Connect's callbacks, and the web one
  beneath its assets' prefix**, as it starts, its route a literal path.
- **A browser's guest is one claim per browser and what it presents:** every form it sends converges on one guest, a lost
  answer is given back to a sign-in the browser begins presenting no session, presented since or not, and a reservation over a
  session that isn't live is one per browser.
- **An explicit sign-out ends what its session moved to and the browser hasn't presented,** racing that one's first
  presentation on its own record: a sign-in's answer delivered after the sign-out signs no one in.
- **A sign-out's revocation is asked again by every replica until acknowledged** (`IWebSessionStore.RevokingAsync`,
  `WebSessionRecord.Revoking`), never left to the browser coming back.
- **A person's sign-in begun with no session takes the browser's guest claim before it writes,** and a guest's merge marks
  its session before asking the provider, so of two begun from the same view one goes on.
- **A sign-in carries a guest a first form made and never got the answer of:** begun with no session, it's given that
  guest back and merges it; a person's callback finds a guest claimed or made since its challenge and writes nothing, its
  try carrying the guest.
- **A sign-in begun from another site takes one step of the web's own first** (`/sign-in/continue`, `o.Paths.Continue`, its challenge
  protected, the app's handler not run again), so the browser's Strict antiforgery cookie is read; a browser with none is
  given its first.
- **A sign-out ends what the session holds as it's written,** read again across a sign-in's mark or move, and a sign-out
  with no session retries its claim's write; a sign-in's callback that loses writes and revokes nothing.
- **A token a refresh rotated after the browser signed out is kept with the sign-out's own before it's revoked,** so every
  replica's worker asks again until the provider acknowledges it; each record is asked alone.
- **A refresh is held to its session's generation, never its epoch:** a merge's mark no longer drops its rotated token.
- **`SignInAsGuestAsync` takes only a POST whose antiforgery token validates,** and a form key whose time no clock reads is
  `guest.key_missing`.
- **`IWebSessionStore` and `WebSessionRecord`:** where a web keeps its browsers' sessions, read and written only over the
  version read, atomically; registered by the app for a provider other than Levee.Identity.
- **`GuestKey`:** the key a plain form that starts a guest carries, fresh as its page renders, so the form sent again gets
  the same guest; `GuestKey.Field` names the field an endpoint reads it from.
- **A sign-out revokes the refresh token of the ticket it cleared,** a refresh its own request made first included, and a
  refresh answered after the browser signed out revokes the token it was answered.
- **A refresh its requests share claims, asks the provider and publishes on its own,** within its claim, so a request that
  stops waiting loses nothing the provider answered.
- **A web's session cookies are its by their exact name:** a web whose name extends another's on one path never opens or
  deletes the other's.
- **A post fragment that starts its visitor's guest writes under its form's key:** an `HxForm`'s post whose component
  calls `SignInAsGuestAsync` and then `LeveeClient.SendAsync` sends that write under the form's key, so the form sent again
  after its answer was lost is the same guest writing once, where each submission had gone under a fresh key. The posted key
  is installed whoever is signed in as the component starts.
- **A sign-out's refresh token is revoked however its request goes:** it's kept with the end that cleared it until the
  provider acknowledges its revocation, asked under a bound of its own (10 seconds), never the request's, so a browser that
  disconnects as its sign-out lands, or a store's answer lost after it kept the end, no longer leaves the token unrevoked;
  one the provider couldn't take is asked again, beside the request, as the browser comes back, carried to whichever
  credential it goes on with, for as long as the store keeps that credential's record (a day past its session's end). Only
  the endpoint's own 200 forgets it: a revocation endpoint the discovery document names but the web may not send its
  credentials to (http outside Development), or one answering from a page it redirected to, keeps it, and a first
  discovery the provider is slow to answer holds the sign-out no longer than the revocation's bound.
- **A guest a browser's claim holds is never written over by a person's sign-in:** a callback that finds the browser's guest
  claim naming a live guest, presented since the callback left included, writes nothing, and its try (or any sign-in the
  browser begins presenting no session) gives that guest back and carries it into the merge.
- **Every challenge that can install a session takes the same-site step,** a guest's start (`/guest`, `o.Paths.Guest`) included; a guest's
  start whose browser holds a guest already is that guest, nothing asked of the provider. A continuation is checked as its own
  browser's before anything else: any other is the step taken again, what the app asked kept, and a browser that keeps no cookie
  through two steps is the page to try again, never a session bound to no browser.
- **One sign-in carries one transfer, recovered by its member alone:** two challenges at once share the guest's transfer; a
  callback is held to it; the session a merged sign-in moved on from keeps it until the browser presents the person's, so a lost
  last answer is recovered by that person's next sign-in, and another person's is refused (`guest_moved`), the browser as it was.
  A form starts no new guest while it's outstanding (the browser's guest claim is marked before the transfer is kept anywhere):
  `SignInAsGuestAsync` answers `unauthenticated`, and the browser signs in.
  An app's refusal (`guest_refused`) keeps it too, since a try begun before may still move the guest: that person's next try
  is answered the same while the sign-in is kept, another person's asks afresh. An explicit sign-out drops it and frees the
  browser for anyone's sign-in.
- **A refreshed token the session store doesn't take is kept until it does:** a web over a store of its own holds a
  rotated refresh token whose publication (or, after a sign-out, whose queueing for revoking) the store didn't answer,
  and its revoker writes it again on each pass, where it was given up after one read
  ([decision](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **`SignInAsGuestAsync` checks the form's antiforgery proof before it reads the form:** a form the antiforgery middleware
  refused is answered `guest.key_missing` (400), never the exception ASP.NET throws when such a form is read.
- **A web never signs out a guest the provider hasn't ended:** over a store of the app's own, `SignOut` ends the guest's
  session at the provider first and writes nothing where it can't be asked; a front-channel sign-out leaves a guest's
  cookie as it is. A refresh answered late keeps its new refresh token, written as the cookie's handler writes a sign-in
  (its ticket store too), and refuses that request (`session.unavailable`).
- **A web's session outlives a refresh the provider can't answer:** past its access token's expiry the request is refused
  (`session.unavailable`) and the cookie kept, never cleared, so a guest, whose cookie is its only credential, goes on
  once its move is settled, and a person once the provider is back; the web's sign-in path (its GET) goes on as no
  one, so a sign-in carrying a guest's merge still to be answered starts from it, and the refusing page offers it; one
  that comes back to another guest's session kept so writes nothing over it.
- **A sign-in over the provider's guest the web holds merges it,** its challenge bound to the guest as a web-made guest's
  is; an unbound sign-in coming back to a guest held since writes nothing. A refresh refused `invalid_client` keeps the
  session as a provider out of reach does.
- **A web's guest whose merge the app refuses is kept:** the provider answers `guest_refused`, and the web writes no
  cookie and answers its refused sign-in's page (400), the guest's session as it was.
- **Development's sign-in (`MapLeveeDevelopmentSignIn`) holds its return address as every sign-in does:** one with a control
  character goes home.
- **A `returnUrl` that isn't the web's own goes to its root on every path that takes one:** the sign-in path, a guest's
  start, `SignInAsGuest` and `SignOut`, where most of them answered 400 and the provider's pages went home.

### Levee.Cli
- **`levee new` and `generate web` write the web's sign-in pages:** `AddLeveeWeb(o => ...)` naming `SignOut.razor`,
  `SignInFailed.razor`, `SessionUnavailable.razor` (and `DevelopmentSignIn.razor`) in the web's `Components`, each inside
  `Shell.razor`, the document `App.razor` now renders.
- **`levee new` declares the app's leads from its name** (`acme_`, `acmec_`, `acmek_`), once, `<App>Credentials.Leads` in
  its Contracts, which its composition passes and its Tool and pipeline fixture write; `dotnet levee dev` writes the leads an app declares where neither its migrations nor its
  Tool do, and `dotnet levee db leads` prints the owner's SQL that writes them; both read the composition's own
  declaration (in the lambda `AddLeveeOperations` is passed, or the property it names, declared in its project or one it
  references, each lead a plain literal), never a migration's, and write nothing where they can't read it whole, nor
  where it's declared on a condition (a branch, `#if`, a loop, `?`, a `try` with a `catch`, an earlier `return`), which
  `db leads` says.
- **`dotnet levee db isolate` takes no `--type`:** every key is compared as its column's text.
- **`dotnet levee new` scaffolds `tests/<Name>.UnitTests` and `tests/<Name>.PipelineTests`**, the pipeline's fixture the
  run's, so its classes run in parallel, each test on a tenant of its own; a web adds `tests/<Name>.BrowserTests`, its page
  tests and a Playwright test of its home page. The brief's index names the three
  (`dotnet levee brief --need a-test-in-the-project-for-what-it-needs`).
- **`dotnet levee brief` prints an index, and `--need <name>` each entry:** every need on one line, its name and what to
  write for it; `--need` prints its entry, every shape for the need (Levee's, and in an app its own and its modules'), each
  with the section to read before writing it. Above the index, where what every need sits in is read; the inlined model,
  the entries and the rule list are no longer printed whole, so the brief has no ceiling
  ([the brief grows without a ceiling](docs/decisions/the-brief-grows-without-a-ceiling.md)). The command, said once
  above the rows, keeps the Host and `--no-build` it was run with; a need's name is its anchor on
  [the needs page](docs/reference/needs.md).
- **`levee new`'s `AGENTS.md`:** reads the index first, then `dotnet levee brief --need <name>` before writing a need.
  An app scaffolded before can say the same.
- **`levee new` declares the app's credential leads once,** `<App>Credentials.Leads` in its Contracts: the composition, the
  Tool and the pipeline fixture each read it, where each held a copy, so moving a lead as sign-in.md says no longer leaves
  a Tool rewriting the old ones and a Host that doesn't start.
- **`dotnet levee dev` and `db leads` read the property the composition names in a project it references.**

### Levee.Testing
- **`LeveeWebSession.CookieAsync`'s session is whole in its cookie,** read as it is with no provider and no store, as before.

### Levee.Analyzers
- **[LEVEE189](docs/rules.md#levee189-an-isolations-schema-is-named):** an isolation's schema passed by position, where
  a column's type went before 0.15.0, is refused; it's named.
- **Tests split by what they need** ([its decision](docs/decisions/tests-split-by-what-they-need.md)): `UnitTest`,
  `PipelineTest` and `BrowserTest` roles. A unit test that reaches `Levee.Testing`, Testcontainers, Npgsql, EF Core (its
  in-memory and SQLite providers too), another database client, `WebApplicationFactory` or Playwright, by its own references,
  a project's it references or what its run loads, fails the build (LEVEE193); so does a pipeline test that references
  Playwright (LEVEE194). A unit test references no Host, Composition or Tool, and composes nothing.
- **The Adapter role's description** names a module's `[ModuleModel]` and `modelBuilder.MapModules()` again.
- **LEVEE189's Fix says what a call that named a type no key is (`numeric`) does:** the column moves first, in a new
  migration, and the call moves there, after it.

### Docs
- **An app owns every URL and every page its people see,** in the principles and AGENTS.md: a web's pages are its own
  components (the web guide's [A page Levee's sign-in answers with](docs/web.md#a-page-levees-sign-in-answers-with));
  Levee.Identity's are still the provider Host's defaults, each replaced by a page of the Host's at its path, until 0.17.0
  makes them the app's components ([decision](docs/decisions/an-identity-page-the-apps-own-component.md)).
- **[Sign-in](docs/sign-in.md#your-credentials-prefix):** the app's credential prefixes, and registering them with a
  secret scanner.
- **Deploying: behind a proxy, in a sub-folder** — the forwarded headers, the paths, the documents a proxy forwards.
- **[Postgres & RLS](docs/postgres.md#setup-as-the-owner):** a key compared exactly, the key column's types, and upgrading
  to it; [Aggregates](docs/aggregates.md) on a child's key under a collation.
- **[A scope key compared exactly in every isolation](docs/decisions/scope-keys-compared-exactly-in-every-isolation.md):** built.
- **[Three test projects](docs/testing.md#three-test-projects):** what each holds, the pre-commit hook running the unit
  tests alone, and CI running the pipeline and browser tests as jobs of their own.
- **The needs page** says each need's name for `brief --need`, and the quickstart shows reading an entry.
- **The principles and AGENTS.md say whose pages are whose in 0.15:** a web's are its own components; Levee.Identity's are
  the provider Host's defaults, each replaced by a page of the Host's at its path, until 0.17.0 makes them the app's
  components ([decision](docs/decisions/an-identity-page-the-apps-own-component.md), [roadmap](docs/roadmap.md)).
- **The release's notes name the 0.15 paths** (`/sign-in`, `/sign-out`, `/sign-in/continue`, `/guest`), and say that
  0.14's `/_levee/guest?resume=1` is mapped by nothing.
- **[Its client secret](docs/sign-in.md#its-client-secret):** the example's `sign_on.configure` answers its declared
  `sign_on.provider_taken` where another tenant's provider holds the id, written through `IFlush` so the key judges it
  as the row is written; two first configurings of one id in one tenant are taken in turn. Any other key taken stays
  `conflict`.
- **The front page's guarantees, and failures.md's, say what holds:** the build refuses a failure code a handler's class returns that none
  of the operations it handles declares, and the dispatcher logs one its own operation doesn't declare and answers it
  as returned, or as `internal` under `RefuseUndeclaredErrors`. An action the vendor holds to no key, or an effect off
  HTTP, is never sent again blind while its marker is pending: the rerun acts again only where the action's read says
  the earlier attempt never landed, and with no read, or one that can't tell, it stays unresolved until the job's
  discard or an operator reconciles it.
- **[A Host's health](docs/deploying.md#a-hosts-health):** the queue's check as Oxbow reports this process's producers
  and its leader.
- **The Examples' Tool registers its web for guests** (`WebClientAsync(..., guests: true, ct)`), so the funnel's own form
  starts a guest against the registration the Tool installs; a test drives that form, sent again after its answer was lost,
  to one note in the guest's partition.
- **A guest's sign-in states its guarantee** (docs/sign-in.md § Guests and the decision): exactly once, to the person who proved
  themselves at that authorization, or kept the guest's and usable, under any one lost, late or reordered response and two
  tabs; what's out of scope; and a seeded model-based test that checks it every run against a real web and Host.
- **Sign-in, the web's session and the trial's notes drop the guest's link and a native guest's proof** where they still
  read as current; the 0.14 → 0.15 removal notices stay. Examples' Tool upgrade is proven on an installation its 0.14
  made, refused, settled and upgraded in place.
- **[Roadmap](docs/roadmap.md):** 0.15.0 records nine open decisions from 0.14.0's release review, its trials and the
  maintainer: hardening before a release candidate, and the docs written for who reads them.
- **[Roadmap](docs/roadmap.md):** 0.16.0, what an agent built seen and run on a developer's machine; 0.17.0, the age of
  the module.
- **[README](README.md) and [the site's front page](https://rkingon.github.io/Levee/):** lead with what Levee is for
  (built for agents, governed by architecture) and how it differs from a framework, then each guarantee it holds with
  the rules, checks and tests that hold it, then each reader's way in: an agent's brief and `llms.txt`, a person's
  hooks. The front page renders the README's block, so the two can't drift; the package's README links each rule's
  page, and its tests and `llms.txt` at the release it ships.
- **Every need the brief indexes has a guide section of its own:** the shape an agent writes, compiled, and for whoever
  reviews it, **Held:** what the build, the start or Postgres refuses, and **You decide:** what's the app's
  ([the docs written for the agent that writes the app](docs/decisions/the-docs-written-for-the-agent-that-writes-the-app.md)).
  A need whose entry named only a rule or a start page (a write sent again, a scope, a flush, a check that needs the
  database, a product event, an adapter's setup, settings, ports and adapters) now names its guide section, a heading two
  needs shared is one per need, and each entry says the shape its section shows.
- **[Deploying](docs/deploying.md#from-014-to-015) has the upgrade from 0.14:** the installers' column type dropped,
  then `UpgradeLeveeSchema()` as the owner before a Host starts.
- **Every package's description, the site's and `llms.txt` lead with "Built for agents. Governed by architecture."**
- **Sign-in says where the leads live and how a move is made**, for an app with a Tool and one without; a guest's sign-in
  says where `prompt=login` is sent (the web's challenge) and where it isn't (the provider's return to the authorization).
- **What a request under an over session sees:** neither a session's end nor a sign-out deletes its credential cookie;
  past the moment a session ended on a request (thirty seconds), and from the next request after a sign-out in another tab,
  the browser is no one, and what needs someone asks for a sign-in ([Webs](docs/web.md#in-production)).
- **A 0.14 web moves its document into a layout component** (`Components/Shell.razor`, `App.razor` becoming
  `<Shell><Routes /></Shell>`) before its sign-in pages compile ([deploying](docs/deploying.md#from-014-to-015)).

### Repository
- **Levee's own tests declare their roles:** `Sample.UnitTests` and `Examples.UnitTests` hold the fixtures' pure tests; the
  docs' app's pipeline tests run in parallel, those sharing a faked wire or running over every tenant in one collection.
- **The Examples' MCP test runs on the migrated schema:** `AgentToolsTests` starts from `PipelineFixture`'s migrations
  rather than a copy of their tables.
- **The Examples run on each Postgres CI names:** `PipelineFixture` starts the image `LEVEE_POSTGRES_IMAGE` names, as
  `AgentToolsTests` does, so CI's Postgres 16 leg runs them on 16; the feed tests read again while a page is held back
  by another test's transaction, then assert the note they wrote.
- **An installation of 0.14.0 is upgraded from in the tests:** its schema, grants and drain as its own CLI prints them.
