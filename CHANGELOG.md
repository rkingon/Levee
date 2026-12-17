# Changelog

## 0.17.2 (2026-12-16)

A patch: a Host stops at once, its signal listener no longer missing a stop as it reconnects and an open subscription stream no longer holding the server's drain for its whole `ShutdownTimeout`; an idempotency key or once marker of any total length, each ledger keyed by its whole key's SHA-256, so a 0.17.0 key at Postgres's index limit no longer blocks the upgrade and 0.17.0 upgrades straight to 0.17.2; the policy readers mended for 0.18's read-once switch (an OAuth holder's policy proven whole, a child compared with its root as Postgres stores them); `dotnet levee dev`'s sign-in reaching the web's callback in Chrome, and a web's cookies named once per checkout in Development; dev's build filter honouring what MSBuild evaluates and the environment in any spelling of its name; and flaky tests fixed at their cause. Deployed 0.17.0 and 0.17.1 Hosts keep working against a database the 0.17.2 Tool upgraded ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172)).

**Upgrading:**

- **In Development, Levee.Web's cookies are named for the checkout:** a browser signed into a web under 0.17.1 in
  Development signs in again once there, and a guest it held there starts afresh. Nothing outside Development changes
  ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172)).
- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it keys the idempotency keys and once
  markers by their whole key's SHA-256, holding both tables, reads too, until it commits: a call reaching either waits
  for it. 0.17.0 and 0.17.1 Hosts keep working after it. From 0.17.0, upgrade straight to 0.17.2 by it: it keeps the key
  at Postgres's index limit that 0.17.1's upgrade refuses ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172)).

### Levee.AspNetCore
- **A Host with an open subscription stream stops at once:** `MapLeveeOperations`' streams now end as the Host begins
  stopping, as `LeveeLive`'s do, where they ended only as its signal hub was disposed, after the server's drain had
  waited for them, so an open `watch` held every stop for the whole `ShutdownTimeout` (and a 30-second grace period ended
  in SIGKILL). A recheck under way ends with it, and a stream still opening is answered `503` (`operation.cancelled`).
  A stream ended so sends no `completed`: a live page's browser opens it again and is brought up to date, as after any
  break; a `LeveeClient` enumeration ends as it does on `completed`, so a reader of its own opens it again to go on
  following, and reads what is from its opening items (there is no cursor to resume from).

### Levee.Cli
- **`dotnet levee dev` builds a test project an import makes another role:** a project whose own file sets a test's
  `LeveeRole` is left out of dev's first build only where MSBuild evaluates it as one still, after what it imports and
  under the properties the solution's build gives it, the configuration and platform the solution maps it to among
  them; one a `Directory.Build.targets`, an import after its role or a targets path it names makes another role, that
  MSBuild can't evaluate, whose configuration in the solution dev can't read (a `.slnx` that maps it, or an environment
  naming two in two spellings), or that the solution's whole configuration MSBuild writes changes, is built, where
  0.17.1 left it out as its file read. What dev runs is still what each project's own file names.
- **dev reads an environment in any spelling of its name:** `DOTNET_environment` or `aspnetcore_environment`, inherited
  or in a launch profile, is read as the host's configuration reads it, where 0.17.1 took the process as running in
  Development and gave it the database, the collector's credential and the providers' stand-ins; two spellings in one
  launch profile no longer fail reading its settings. A variable dev sets for a process (the Tool's
  `DOTNET_ENVIRONMENT=Development` among them) replaces every other spelling of it the process would inherit.
- **The scaffold's `Authentication` summary says what it registers:** outside Development no scheme until the app's own
  (`JwtBearer`) is added, so every caller there is anonymous; it said the app's own ran everywhere else.
- **`generate adapter` says it wrote the address placeholder only where it did:** a preview says `--write` writes it,
  `--write` that it's written, and a run that finds it there that the Host's settings hold it; with several Hosts, or a
  Host whose settings already name the vendor otherwise, nothing is written and nothing is said to be.

### Levee.EntityFrameworkCore
- **A key of any length claims an idempotency key and a once marker:** each ledger is keyed by `ledger_key` alone, the
  SHA-256 of its five parts' own SHA-256s in turn (a null scope apart from any text), kept by a trigger, where 0.17.1
  kept each part whole but the holder and a long one failed the claim past Postgres's 2,704-byte index entry (`54000`),
  a long subject or holder among them; the `Idempotency-Key` a caller sends is still 1 to 255 characters. Every writer
  still compares the key whole, and refuses a row of another key under the same `ledger_key`, another scope's included,
  rather than reading, removing or taking it. The writers' signatures and answers are 0.17.0's, whatever the session's
  `standard_conforming_strings`. See [the decision](docs/decisions/a-ledger-key-of-any-length.md).
- **An OAuth grant on a table held by holder** is kept only where its `levee_holder` policy is the one
  `EnableScopeHolderIsolation` writes, whole, each call as it is or read once a statement, as a Host's start proves it:
  one that only read Levee's two holder functions and its column (a case-blind comparison, the project's rows left out,
  no check or another) kept a grant before, and is refused now (`LV004`). The database's check moves with the release's
  migration, `UpgradeLeveeSchema()`.
- **An aggregate's child is compared with its root as Postgres stores their policies too,** each column its number,
  read through the key as the root's, beside the printed text the start renamed: a child whose key column is named `text`
  (renamed with the cast) or a keyword such as `nullif` (paired with no key) is held as its root is, rather than refusing
  the Host's start, and a policy of the app's reading another table's column no longer asks the key for the child's
  column of that number. Every child 0.17.1 held is held still, proven wholly as it proved it, and one keyed to its root
  by a column twice no longer fails the start's check; a child 0.17.1 found no key for is held only by what its policies
  do.
- **A Host stops however soon after its signal listener delivers:** a stop landing as the listener began waiting again
  (a watch that ends on a signal, or on the refresh a reconnect sends, then the Host disposed) could be missed by
  Npgsql's wait, leaving the Host's disposal waiting forever. The listener's wait now looks at the stop again each second,
  or at each keepalive where its connection sets one (`KeepAlive`), whose interval it keeps.

### Levee.Identity.Host
- **The dev sign-in page's form reaches the web's callback:** under `dotnet levee dev`, where the web runs on another port
  than the Host, Chromium and WebKit blocked the sign-in's last redirect, to the web's callback, by the page's
  `form-action 'self'`, leaving the browser on the page; the page now names that callback's origin too, where the web's
  confidential client is registered with it on this machine (never a third party's) ([decision](docs/decisions/the-dev-sign-in-page-reaches-the-webs-callback.md)).

### Levee.Web
- **Two checkouts of one app on localhost keep their own sessions:** in Development every cookie Levee.Web names carries
  the checkout (its content root's hash) after the web's name, so one checkout's web no longer clears the other's session
  credential as one it can't open, nor overwrites its antiforgery or Development sign-in cookie. A name the app sets keeps
  it, but an antiforgery name under ASP.NET's own `.AspNetCore.Antiforgery.` prefix, which Levee names as before ([decision](docs/decisions/a-webs-cookies-per-checkout-in-development.md)).

### Docs
- **Ending a web's session from the app's own code:** `HttpContext.SignOutAsync` of the session's scheme ends the session
  the store keeps, its refresh token revoked, sending the browser through no provider's sign-out;
  `LeveeSignIn.SignOut(returnUrl)` where it can be the answer; deleting the cookie ends nothing ([Webs](docs/web.md#in-production),
  [decision](docs/decisions/an-apps-own-end-of-a-web-session.md)).
- **The Drive consent examples escape the tenant:** the Host's form action and the Host's and web's return address put
  the tenant back as the one segment it came in as (`a%23b`, never `a#b`, which the browser reads as a fragment), in
  [connections](docs/connections.md) and [rules](docs/rules.md).
- **[From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172):** the release's migration, the straight upgrade from
  0.17.0, and Development's cookies named for the checkout.
- **[Roadmap](docs/roadmap.md):** the scope's policy read once a statement is written by 0.18's Tool, once 0.17.2 Hosts
  are deployed ([its decision](docs/decisions/the-scope-policy-read-once-a-statement.md)).
- **From 0.17.1 to 0.17.2** ([deploying](docs/deploying.md#from-0171-to-0172)) says a 0.17.2 Host on a schema not yet
  upgraded keeps that release's limit: on 0.17.0's, a long holder's key or once marker still fails (`54000`).
- **A JSON Lines drain's relative directory** ([events](docs/events.md)) lands in the Host's project under
  `dotnet levee dev`, where `dotnet watch` reloads the project for every batch: exclude it, or set `Events:Directory`
  outside it.

### Repository
- **A library built again keeps its recorded compile whole:** the Docs tests' reach check no longer fails after a second
  build because the incremental clean deleted the generated files the record names, and a build after one went missing
  compiles again (`src/Directory.Build.targets`).
- **Tests that set the process's environment run alone** (CLI suite), and the audit's marked-value check uses values no
  row's key or version can read as. `ScaffoldToolTests` moves from the CLI suite's rest to the pipeline shard.

## 0.17.1 (2026-12-16)

A patch to 0.17: a holder of any length fits the idempotency keys and once markers, keyed by its hash from 32 bytes on; a Host reads the scope's policy in the form read once a statement beside today's, ready for a later Tool to switch to it; `dotnet levee dev` gives each Host a credential of its own and its trace names the login each statement ran as; `dotnet levee new` ships its first migration, `dotnet-ef` pinned and, with `--tool`, the owner's work whole; flaky tests are fixed at their cause, and CI runs faster.

**Upgrading:**

- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it keys the idempotency keys and once
  markers by a holder's key, holding both tables until it commits: a call reaching either waits for it. 0.17.0 Hosts
  keep working after it, but for a key at Postgres's index limit whose long holder compressed small, which it refuses
  ([From 0.17.0 to 0.17.1](docs/deploying.md#from-0170-to-0171)).
- **An app scaffolded before 0.17.1** keeps what it has: nothing of the scaffold is rewritten. To take what a new one
  ships, pin `dotnet-ef` beside `levee.cli`, add the design-time factory and a first migration calling `AddLeveeSchema()`
  ([Migrations](docs/postgres.md#migrations)), and give its Tool the roles and grants of
  [the Tool, whole](docs/postgres.md#the-tool-whole) ([From 0.17.0 to 0.17.1](docs/deploying.md#from-0170-to-0171)).

### Levee
- **A dev trace names the login each statement ran as:** `dotnet levee dev trace` and the UI show `as <login>` beside each
  statement (`role` in JSON), the login its connection signed in as, for a data source `LeveeDataSource.Create` built in Development,
  whatever name the app gives it; one built otherwise names none, unless the app gives it the name of one Levee
  built, whose login it's then said as ([trace](docs/dev.md#trace)).

### Levee.Cli
- **`dotnet levee dev`'s build keeps every project its solution builds, of any kind:** a `.sln`'s entry that isn't a
  `.*proj` (a `.build` or `.targets` project) is built with the rest, where it was left out; a solution folder is none
  ([developing locally](docs/dev.md#you-write)).
- **A web beside several listening Hosts:** `dotnet levee dev` gives it no `Levee:Platform`, since which Host's catalog it
  calls isn't dev's to choose, and now says so for each web whose own settings set none, with the Fix: set
  `Levee:Platform` in its settings for the environment it runs in, the Host's port pinned, or run the web with one Host. A
  generated web's refusal no longer says to run `dotnet levee dev` (it may already be under it): set `Levee:Platform`
  ([webs](docs/web.md#the-dev-loop)).
- **The scaffold Host's authentication comment** says what holds outside Development: no scheme, so every caller is
  anonymous until the app's own authentication is wired, not that the Host refuses to start.
- **The dev UI's playground** says a Development token is read by a Host that registers `AddLeveeDevelopment()`, true of
  a Host on API keys alone.
- **`dotnet levee dev` builds the solution less its tests:** its first build leaves out each project whose own file sets
  a test's `LeveeRole`, unconditioned, through a filter of the solution it writes to `.levee/dev-build.slnf`. A
  PipelineTest project so marked that LEVEE127 still holds to an outcome no test asserts no longer keeps a Host from
  starting and saying what it refuses; one whose role is imported or conditioned is built, and still does. `dotnet
  test` and a build of the solution fail on it as before ([developing locally](docs/dev.md#you-write)).
- **The dev UI's view stays the one chosen:** a view left before its answer came (the calls list a launch opens on, say)
  no longer replaces the next one when that answer lands late; its reads are cancelled as the next view starts.
- **Each Host `dotnet levee dev` runs holds a credential of its own:** `LEVEE_DEV_TOKEN` is now that Host's, made from the
  run's token for its launch and project, never the run's token itself. The collector takes it only for what a Host
  sends (its records, and a sign-in's take from a Host that signs people in). Every proof before a replay or a playground
  call is made with it, so what a Host is handed no longer reads another Host's records, drives the CLI's routes, or
  answers as another Host (the run's token stays in the checkout's `.levee`, readable by the developer's user, which a
  Host's code runs as). A second `dotnet levee dev` of the checkout joins only a collector of the same tool: stop a
  0.17.0 `dotnet levee dev` of the checkout before starting one of this release, since neither joins the other's. Nothing
  changes on the Host's side ([the collector](docs/dev.md#the-collector)).
- **`dotnet levee dev` reads a launch profile's environment as the process is handed it:** each `%NAME%` expanded from
  what it's started with, and an empty `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT`, alone or beside another, an
  environment named nothing, never Development: a Host handed one is given neither the database nor the collector, and
  `dev signin` arms for the client the web runs with, or asks for `--client` where it can't say. What dev sets for a
  process is unchanged ([Known limits](docs/dev.md#known-limits)).
- **`diagram` reads a table raw SQL may have dropped soundly:** a call under a branch no longer lists it again, nor
  first lists a table only it names, and EF's `CreateTable` after the SQL lists it afresh; a `create table if not
  exists` after SQL it can't read leaves what's on the table unknown.
- **`diagram` reads `Sql(LeveeSchema.CredentialLeads(...))` as Levee's own:** a context whose migration writes its
  credential leads, as [the guide](docs/sign-in.md) has it, has its tables counted; the Examples app's architecture
  page lists its tables.
- **`new` ships what a first deploy needs:** `dotnet-ef` pinned in the tool manifest at the EF Core Levee is built on (a
  repository's own pin kept), the design-time factory beside the context, and the first migration,
  `00000000000000_Initial`, making Levee's schema with `dotnet ef`'s own snapshot of the scaffold's model; the pipeline
  fixture builds its database from that migration. `--tool` writes the owner's work whole: the migrations, Oxbow's
  tables, the roles the Hosts connect as (a password, where the Tool is given one, set only as it makes the role), then
  the modules, the credential leads and every role's grants in one transaction; a drain's role and grants are the
  app's to add with the drain it composes. With a Tool, `new`'s next steps name it rather than `db schema` and `db grants`
  ([Quickstart](docs/quickstart.md), [the decision](docs/decisions/the-scaffold-ships-its-first-migration-and-the-tools-grants.md)).
- **`generate adapter` beside a hand-written adapter:** a port with one adapter and no setting is still refused, and the
  Fix now says both ways out: remove the adapter to replace it, or keep it serving by a setting that defaults to it
  (`[Port(SelectedBy = "Providers:<Name>", Default = "<its-name>")]`, `[Adapter("<its-name>")]`), after which the vendor is
  scaffolded and the setting left unset, so no Host moves to the vendor unasked
  ([its decision](docs/decisions/a-vendor-scaffolded-beside-a-hand-written-adapter.md)).

### Levee.EntityFrameworkCore
- **A holder of any length claims an idempotency key and a once marker:** each ledger keys the holder by `holder_key`, its
  bytes under 32 of them and its SHA-256 from 32 on, kept by a trigger, where 0.17.0 kept it whole and a long one
  failed the claim past Postgres's 2,704-byte index entry. Every writer still compares the holder whole, and refuses a row
  of another holder under the same key rather than reading it. The writers' signatures and answers are 0.17.0's. See
  [the decision](docs/decisions/a-holder-of-any-length-in-the-ledgers.md).
- **A transaction pool's route is read without Npgsql's internals:** a host's own port is split off as Npgsql 10 does,
  in Levee's own code; a single socket path with a colon in it (`/run/pg:x`, `@pool:6432`) is now one route as Npgsql
  reads it, where it was refused or mistaken, and a port Npgsql refuses (`db:0`, `db:port`) is no route.
- **A Host proves a policy whose calls are read once a statement**, beside the form Levee's installers write today: a
  delivery's root, a sealed row's handover, a plan's tables, the start's exact keys, holders and aggregate children and
  an OAuth grant's table (`levee_oauth_grant_kind`) accept either, each policy whole in one form; the table naming each
  partition's parent, each expression of a write policy in either, since each alone admits the platform alone. No
  installer writes it and no upgrade moves to it yet; a later Tool switches once this release's Hosts are deployed
  ([the scope's policy read once a statement](docs/decisions/the-scope-policy-read-once-a-statement.md)).
- **The start reads the table naming each partition's parent as Levee wrote it in a session that quotes every
  identifier**, where it named a policy of Levee's own as admitting a partition's write; and maps an aggregate child's key
  column named as one of Levee's functions to its root's without renaming the call.

### Levee.Http
- **A recorded provider's replayed answer reads `replayed`, not `captured`:** an answer from `.levee/recordings` (a
  second `--record` send, a stand-in's `Vendor.Recorded()`) is a trace step of its own kind; in JSON its disposition stays
  `captured` with `replayed: true` beside it, so a collector before 0.17.1 still reads it ([providers](docs/dev.md#providers)).

### Levee.Identity.Host
- **Dev sign-in's start check asks an `AudienceValidator` of the app's of a token:** one the dev provider issues the
  client, as its handler would hand it (`JsonWebToken`, or `JwtSecurityToken` with `UseSecurityTokenValidator`); one
  that refuses it is still asked without one, as before.

### Levee.Web
- **A page's refusal names its placeholder first:** the Fix for a page the web doesn't name (`ConsentRefused` and every
  other) and for a route constraint says what goes in place of `<YourConsentRefusedPage>` before showing
  `o.Pages.ConsentRefused<<YourConsentRefusedPage>>()`, so the doubled brackets read as a placeholder.

### Docs
- **A Host's consent form is the app's component:** its token rendered by `<AntiforgeryToken />`, and no separate
  `AddAntiforgery()` where the Host names its refusal's page, which composes components and antiforgery with them; a Host
  rendering no components still writes its form from `IAntiforgery` ([a user's consent](docs/connections.md#a-users-consent)).
- **Third-party clients open with what they take:** the issuer and `o.ThirdPartyClients()`, the resource's mark, the
  delegate record and each word's line, then what's optional and its default. A partition's name has a section of its
  own: left out, the consent page and Connected apps show the key ([third-party clients](docs/sign-in.md#third-party-clients)).
- **The roadmap names 0.17.2 and 0.18.0:** the scope policy's switch, and, as open decisions, a consent mapped by one
  call, third-party clients with fewer pieces, and a module's Host side activated by composing it.
- **[Operations' known limits](docs/operations.md#known-limits):** a holder's length is no longer one.
- **From 0.17.0 to 0.17.1:** a 0.17.1 Host starts on the schema before the release's migration and serves as 0.17.0
  does there, a long holder still failing; run the Tool first ([deploying](docs/deploying.md#from-0170-to-0171)).
- **NuGet's lag after a release** covers `dotnet tool update` and `dotnet tool exec levee.cli@<version>` (a `new` too), not
  only a restore's `NU1102` ([upgrading](docs/deploying.md#upgrading)).
- **A captured provider's key in Development:** what to set today, and why it's still asked for
  ([dev](docs/dev.md#inbox); [its decision](docs/decisions/a-captured-providers-key-in-development.md)).
