# Changelog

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

## 0.17.0 (2026-12-16)

The age of the module: what an app opts into comes as a module, a package composed by one reference from the project that declares its context, its schema installed by the owner after the app's migrations, its options its own, its Host side a package a Host references, and its hooks and jobs registered beside Levee's own; a module left out fails the build. Levee's core keeps the guarantees (the pipeline, scope and row-level security, audit, jobs, provider sends, health), and sign-in, API access, invitations, product events' drains and a vendor's deliveries move out of it into modules of Levee's own, with outbound webhooks and a tenant's plan, flags and settings new beside them, every table, row and queued job kept from 0.16. A holder below the scope holds a row to an agent's or a source's key inside its scope, by Postgres as the scope is, closed by default. A user's consent is begun by Levee, its authorization request, PKCE and callback checked, the verifier never in the browser. A credential is issued as a resource, its caller what it was issued for, so a write takes the resource from its caller, never its input. An app owns every page and path: Levee.Identity's pages are the app's own components, and every route 0.17 maps is a plain default the app moves, nothing under `/_levee/`.

**Upgrading:**

- **Run `migrationBuilder.UpgradeLeveeSchema()` as the owner, then Levee's grants again** (`dotnet levee db grants`), as
  [from 0.16 to 0.17](docs/deploying.md#from-016-to-017) orders them: it adds `levee_holder()` and `levee_holders_any()`,
  which `EnableScopeHolderIsolation` refuses a schema without, and gives the idempotency key, the once markers, the audit,
  billed sends and job ends their holder (keys widened in place, every row kept, each from before holding none); the
  grants hold a job's holder in the queue's guard (`levee_oxbow_holds`) and in a job's cancel. A schema not yet upgraded
  refuses a held call's idempotency key rather than answer it across holders. An app that holds no table changes nothing
  else.
- **`IHeldPrincipal` is an `IScopedPrincipal`:** a principal declaring `IHeldPrincipal` alone implements `ScopeKey` (its
  scope from its credentials); one declaring both, as every held caller does, is unchanged ([deploying](docs/deploying.md#from-016-to-017)).
- **Upgrade every process that works a queue before a producer enqueues a held job.** A worker from before reads no holder ([deploying](docs/deploying.md#from-016-to-017)).
- **An app with agents restores them holding `job.Holder`** in its `IJobPrincipals` (or returns the job): a job restored
  holding another holder, or one where the job holds none, is cancelled ([deploying](docs/deploying.md#from-016-to-017)).
- **A held table that keeps a `Sealed<T>`, an endpoint or an OAuth grant declares its holder** on its mapping
  (`e.HasScopeHolderIsolation(c => c.Holder)`), or the Host doesn't start. Give an existing credential row its holder in an
  operation (`Holders = Holders.Any`), not in SQL: the save seals it again under the holder; one moved in SQL no longer
  opens. Disconnect a row's OAuth grant before giving the row a holder, and consent again as the holder ([deploying](docs/deploying.md#from-016-to-017)).
- **API keys, registered clients and credential leads are a module of Levee's own, `Levee.ApiAccess`:** an app that issues
  or reads them references it from the Adapter project that declares its context, `<PackageReference Include="Levee.ApiAccess" />`
  (LEVEE210 names the project), and a Host calling `AddLeveeApiKeys()` references `Levee.ApiAccess.Host` too (LEVEE198 holds
  the module composed). Tables, rows, keys under `lvk_` and clients under `lvs_` are kept
  ([API keys, registered clients and credential leads as a module](docs/decisions/api-access-as-a-module.md); [deploying](docs/deploying.md#from-016-to-017)).
- **The owner installs it, every deploy, after a migration calling `migrationBuilder.UpgradeLeveeSchema()` of this release:**
  `LeveeSchema.Modules(LeveeComposition.Modules)`, then the leads (`LeveeSchema.CredentialLeads`), then the grants ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A Host
  composing it doesn't start until it's installed and granted.
- **A Host on Postgres that declares credential leads without composing API access doesn't start.** Without keys or
  clients, take `o.CredentialLeads(...)` out of `AddLeveeOperations` ([deploying](docs/deploying.md#from-016-to-017)).
- **`dotnet levee new` composes no API access unless asked, `--api-access`** (it implies `--tool`; [deploying](docs/deploying.md#from-016-to-017)).
- **An authorization request, a PKCE verifier or a callback of the app's own fails the build** ([LEVEE250](docs/rules.md#levee250-a-users-authorization-request-is-begun-by-levee), [LEVEE251](docs/rules.md#levee251-a-users-pkce-verifier-is-made-and-kept-by-levee), [LEVEE252](docs/rules.md#levee252-a-consents-callback-is-mapped-by-levee)). Grants consented to before keep working. The move ([A user's consent](docs/connections.md#a-users-consent)): the settings gain the vendor's authorization endpoint, `new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl)`, and the options its scope and parameters; the port's consent becomes `BeginConsentAsync(grant)` and `FinishConsentAsync(callback)`; the connect operation answers `OAuthConsentRequest` (`Idempotency.None`), the consent operation takes `OAuthConsentCallback`; the row's attempt and its `Restart`/`Finish`, and the web's own routes, go for `LeveeConsent.Begin` and `MapLeveeConsent` ([deploying](docs/deploying.md#from-016-to-017)).
- **Levee's schema keeps consents' attempts** (`levee_oauth_attempt` and its writers): run `migrationBuilder.UpgradeLeveeSchema()` and the runtime role's grants (`dotnet levee db grants`); a Host keeping grants doesn't start until both have ([deploying](docs/deploying.md#from-016-to-017)).
- **A web that maps a consent's callback names the page a refusal answers with:** `MapLeveeConsent` doesn't start until
  `AddLeveeWeb(o => o.Pages.ConsentRefused<YourPage>())` names one (`@inherits LeveePage<ConsentRefusedState>`). Mark the
  begin's route `.DisableAntiforgery()`: the begin checks the form's token itself, and the web's own check would answer an
  expired form before it, never on that page
  ([decision](docs/decisions/a-consents-refusal-is-the-apps-page.md); [deploying](docs/deploying.md#from-016-to-017)).
- **Product events' drains are Levee's events module:** reference `Levee.Events` from the project that declares the app's
  context, and move each drain into `AddLeveeOperations`: `o.Events(e => e.Drain(name, from, create, d => ...))`, where
  `oxbow.AddLeveeEvents(name, from, create, o => ...)` was; `LeveeEventOptions` is `DrainOptions`, its members the same. A
  method that reads the configuration to declare them may take the module's options (`EventsOptions`), as one taking a
  builder does (LEVEE039). Nothing else changes: the drain's job (`levee-events:{name}`), its cursor and its rejections are
  0.16.0's ([deploying](docs/deploying.md#from-016-to-017)).
- **The owner's deploy installs the module before the grants:** `LeveeSchema.Modules(LeveeComposition.Modules)` after the
  migrations, then `LeveeSchema.Grants` and `LeveeSchema.DrainGrants`, as `dotnet levee new`'s Tool runs them. It takes over
  the drains' tables with every row; a drain in the middle of a pass carries on where it was. An app's migrations alone
  (`UpgradeLeveeSchema()`) don't install it: until the owner's step does, a Host composing the module doesn't start, naming
  the fix, and `DrainGrants` refuses a role that reaches those tables and changes nothing, so a drain still working keeps
  its grants and its cursor. An app's own Tool from before 0.17.0 adds the call: nothing reads the Tool for it, and
  `dotnet levee dev` refuses, once the Tool ran, a module not installed at its version ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **A test's database installs it too:** `Modules = LeveeComposition.Modules` on `LeveePostgresOptions` ([deploying](docs/deploying.md#from-016-to-017)).
- **Sign-in is a module of Levee's own, `Levee.Identity`, and its Host side is a package of its own, `Levee.Identity.Host`.**
  Three references change, and the app doesn't compile, or its Host doesn't start, until each has ([deploying](docs/deploying.md#from-016-to-017)):
  - the Adapter project that declares the app's context references the module, `<PackageReference Include="Levee.Identity" />`
    (where a Host kept referencing it alone, LEVEE210 names the project);
  - the Host that signs people in references `Levee.Identity.Host` in its place (`AddLeveeIdentity`, `MapLeveeIdentity` and
    the namespace `Levee.Identity` are unchanged; LEVEE196 holds both called, LEVEE198 the module composed);
  - the Tool references `Levee.Identity.Host` too, for `LeveeIdentitySetup` (unchanged).
  ([Sign-in as a module of Levee's own](docs/decisions/levee-identity-as-a-module.md))
- **The owner installs it, every deploy:** after a migration calling `migrationBuilder.UpgradeLeveeSchema()` of this release,
  the Tool's `LeveeSchema.Modules(LeveeComposition.Modules)` before the grants, then `LeveeIdentitySetup.MigrateAsync` and
  `LeveeIdentitySetup.Grants` as before ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A Host composing the module doesn't start until it's installed and its functions
  granted. Every user, passkey, external login, consent, OpenIddict application, authorization and token, and web session
  is kept: the store, its schema, its role and its migrations are the same. The platform's staff grants are kept too: the
  module's install takes over `levee_staff` and `levee_staff_link` as core's upgrade made them.
- **`o.Staff()` is the module's:** it compiles where the app composes `Levee.Identity`, from the project that declares its
  context; `IStaff` stays in `Levee`, refused at its call where the module isn't composed ([deploying](docs/deploying.md#from-016-to-017)).
- **Sign-in's options are the Host's:** a helper of a Composition or a Host part taking `SignInMethods` or
  `LeveeIdentityOptions` moves to the Host, since only a Host (or its Tool) references `Levee.Identity.Host` (LEVEE002).
  `AddLeveeSchemeSecrets` stays the Composition's, now in `Levee.Identity` ([deploying](docs/deploying.md#from-016-to-017)).
- **`LeveeOwner.AdoptClientAsync` refuses where the identity provider's store is from before 0.17.0:** run
  `LeveeIdentitySetup.MigrateAsync` first, as the Tool does every deploy ([deploying](docs/deploying.md#from-016-to-017)).
- **A Razor Page of the app's at a sign-in page's area path is no longer the way to replace one:** it still answers, its
  handlers its own, but `o.Pages.Login<SignIn>()` (each page's, `T : LeveePage<LoginState>`) renders the app's component
  with Levee's handlers behind it; remove the Razor Page when its page moves to `o.Pages`
  ([decision](docs/decisions/sign-in-pages-are-the-apps-components.md); [deploying](docs/deploying.md#from-016-to-017)).
- **`LeveePage<TState>`, `PostTarget` and `<PostForm>` ship in Levee.Pages:** same namespace (`Levee.Web`), and a web gets
  them through Levee.Web, so its pages compile as they were ([deploying](docs/deploying.md#from-016-to-017)).
- **Every sign-in page is sent with `Referrer-Policy: no-referrer`,** Levee's or the app's, and so is the provider's error
  page; a page's links never carry its address, a return address or a code's flow in it, to another site ([deploying](docs/deploying.md#from-016-to-017)).
- **A vendor's deliveries are a module of Levee's own, `Levee.Inbound`:** an app with a source (`AddLeveeInbound`) references
  it from the Adapter project that declares its context, `<PackageReference Include="Levee.Inbound" />` (LEVEE210 names the
  project), and each Host that maps a webhook references `Levee.Inbound.Host` too, where `MapLeveeWebhook<TSource>` is now,
  namespace `Levee.AspNetCore` kept (LEVEE198 holds the module composed). Nothing else in the app changes: its sources, hooks,
  polls, sockets and routes are written as they were
  ([A vendor's deliveries as a module](docs/decisions/a-vendors-deliveries-as-a-module.md); [deploying](docs/deploying.md#from-016-to-017)).
- **The owner installs it, every deploy, in this order:** core's upgrade (a migration calling
  `migrationBuilder.UpgradeLeveeSchema()` of this release), then `LeveeSchema.Modules(LeveeComposition.Modules)`, then the
  grants, as `dotnet levee new`'s Tool runs them ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). Its install takes over the inbox, its decisions, the polls' cursors and the
  sockets' claims with every row, and the jobs keep their kinds: a delivery in the middle of its processing is finished by
  its next attempt, a poll resumes at its cursor, a socket's next holder takes over its claim and its cursor.
- **Until the module is installed and granted, a Host with a source doesn't start**, naming the fix; one that composes no
  module doesn't start either, naming the reference. `LeveeSchema.Upgrade` no longer makes the inbox, and
  `LeveeSchema.Grants` grants its functions only where the module is installed, so an installation from before 0.17.0 that
  doesn't compose the module keeps its rows and its app role no longer runs them. A module installed and later dropped is
  left as it was, its functions still granted, as Levee drops nothing ([deploying](docs/deploying.md#from-016-to-017)).
- **A test's database installs it too:** `Modules = LeveeComposition.Modules` on `LeveePostgresOptions`; a faked wire or socket
  driving a poll or a hold in a test root that doesn't compose the module is refused with the reference ([deploying](docs/deploying.md#from-016-to-017)).
- **Invitations are a module of Levee's own, `Levee.Invitations`:** an app using `IInvitations` or an accepting write
  (`Joins = Join.Invited`) references the package from the Adapter project that declares its context
  (`<PackageReference Include="Levee.Invitations" />`), and its Tool installs it with `LeveeSchema.Modules(LeveeComposition.Modules)`
  before the grants, as `dotnet levee new`'s already does ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). A composition root with an accepting write and without the module
  fails the build (LEVEE235). An installation's invitations, pending, accepted, declined and revoked, a partition's and a
  parent's, are kept: the module's install takes over its tables as they are.
- **An invitation's delivery is configured on the module's options:** `o.Membership(m => m....Invitations(send))` is
  `o.Invitations(i => i.Deliver(send))`, and `ParentInvitations(send)` is `i.DeliverToParents(send)` ([deploying](docs/deploying.md#from-016-to-017)).
- **An app that upgrades without composing invitations keeps an earlier release's invitation tables and functions** (Levee
  drops nothing), and its runtime role is granted none of their functions ([deploying](docs/deploying.md#from-016-to-017)).
- **Levee's dev provider's page is `/dev/sign-in`, not `/_levee/dev/sign-in`:** `AddLeveeIdentity(..., o => o.Paths.DevSignIn
  = "/<your-path>")` moves it; a test or bookmark that named the old path names the new one. A Host whose provider page
  answers one segment beneath it under `dotnet levee dev` is refused as it maps, the message naming the override ([deploying](docs/deploying.md#from-016-to-017)).
- **A consent's `returnUrl` is the browser's path, mount and all:** under `/app`, `LeveeConsent.Begin(..., "/app/things")`;
  one outside the mount, or a fallback, goes to `/app/`, as a web's sign-in's does. At the site's root, nothing changes ([deploying](docs/deploying.md#from-016-to-017)).
- **`dotnet levee dev` and the Host it runs are upgraded together:** the collector's proofs are asked by the
  `LEVEE-DEV-HELLO` method, which a Host from before answers with nothing ([deploying](docs/deploying.md#from-016-to-017)).
- **Run `LeveeSchema.Modules` as the owner (the Tool's step), then Levee's grants again:** API access's schema is at
  version 2, its keys gaining the holder they're issued for (every key from before holding none). A Host doesn't start on
  version 1 ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)). An instance of 0.16 still running against it issues, resolves, lists and revokes keys of a scope's own as before.
- **A test double implementing `IApiKeys` implements `IssueForAsync`** ([deploying](docs/deploying.md#from-016-to-017)).
- **A module of Levee's own left out fails the build:** a handler, process, helper, check, grant or adapter taking a port a
  module provides (`IWebhooks`, `IApiKeys`, `IRegisteredClients`, `IInboundDeliveries`, `IPlans`, `IInvitations`, `IStaff`)
  in a root that composes no module providing it is LEVEE235, naming the package to reference. An app that built with such
  a part and never called it references the package, or drops the part ([deploying](docs/deploying.md#from-016-to-017)).
- **Levee.ApiAccess replaces `IApiKeys` and `IRegisteredClients`,** as every module replaces its ports: a fake of either
  registered before `AddLeveeOperations` is the module's now; register it after ([deploying](docs/deploying.md#from-016-to-017)).
- **`LeveeTakesAttribute` is new:** written by the generator on every app assembly, never by hand (LEVEE020; [deploying](docs/deploying.md#from-016-to-017)).
- **A Host composing a drain checks its role as it starts:** a drain whose role lacks what `LeveeSchema.DrainGrants` gives
  it, whose login (`Postgres:Logins:drain`) is unset, or that can't connect, refuses the start, naming the Tool's step. A
  Tool that already makes the role and grants it after Levee's grants changes nothing; a 0.16 drain's role holds the same
  grants ([deploying](docs/deploying.md#from-016-to-017)).
- **A pipeline test's database makes the drains' role with the events module:** `LeveePostgresOptions.DrainRole` unset is
  `drain` wherever `Modules` hold Levee.Events, its login in `LeveePostgres.Settings`. A fixture that set
  `DrainRole = "drain"` may drop it; one whose Host drains only where the login is set (the docs' composition) now drains in
  its tests ([deploying](docs/deploying.md#from-016-to-017)).
- **`Oxbow.DataProtection` comes with `Levee.Inbound`:** an app's own `PackageVersion` and `PackageReference` for it may go ([deploying](docs/deploying.md#from-016-to-017)).
- **The inbound module's schema is 2:** the owner's deploy step installs it as it does every release
  (`LeveeSchema.Modules(LeveeComposition.Modules)`, then the grants), adding `bound_holder` to the inbox with every row kept;
  a delivery from before is bound to no holder and processed as it was. The accepts a Host from before calls stay, binding
  none, through a rolling deploy ([deploying](docs/deploying.md#from-016-to-017)).
- **Holding an existing root's table by holder is a step of its own:** once every Host runs this release, run the migration
  (`EnableScopeHolderIsolation`), then restart every Host, which proves each root's table as it starts
  ([a vendor's delivery bound to a held root](docs/decisions/a-vendors-delivery-bound-to-a-held-root.md);
  [from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **Levee's schema is upgraded, as the owner, before a Host of this release composes a module of Levee's own:** it adds
  `levee_module` and `levee_module_function`, owner-only, and `levee_module_version(text)`, executed by the runtime role
  (granted by Levee's grants). An app that composes no module needs nothing more ([deploying](docs/deploying.md#from-016-to-017)).
- **The owner's Tool installs the modules the app composes, every deploy, after the migrations and before the grants:**
  `LeveeSchema.Modules(LeveeComposition.Modules)`, empty where the app composes none; `dotnet levee new`'s Tool runs it, and
  an app's own Tool adds the call before it composes its first module, as `docs/Examples` does in its grants' transaction
  ([a module of Levee's own](docs/modules.md#a-module-of-levees-own); [from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **Outbound webhooks take subscriptions only once every process that writes runs this release:** an earlier writer says
  no event name to the audit, so the operations its writes ran record nothing for any subscription ([deploying](docs/deploying.md#from-016-to-017)).
- **An operation declaring `Effects.External` alone no longer changes the app's data through Levee's ports:** an
  endpoint's subscription, a plan, a flag or settings, an API key, a registered client, staff, an invitation, a
  membership, a partition claim, a consent, a signal, an inbound replay, or a job it enqueues, starts or inserts through
  Oxbow's client, each refused with its fix where it was allowed. Move the change to an operation that declares the write
  (`Effects.Write`, or `Effects.Write | Effects.External` where it also acts outside the platform). The webhook delivery
  operation stays `Effects.External` alone: what it changes goes to a write of its own ([deploying](docs/deploying.md#from-016-to-017)).
- **From 0.16:** [From 0.16 to 0.17](docs/deploying.md#from-016-to-017) has what an app changes, in order: the packages
  where it uses a module's feature, what the build refuses and what it can't see, the release's migration, the Tool's
  steps as the owner every deploy, then the Hosts, the queue's workers first, and an existing inbound root held by holder
  in a deploy of its own. Every table, row and queued job is kept.
- **Invitations' schema is at version 2:** as the owner, run `LeveeSchema.Modules(LeveeComposition.Modules)`, then the
  runtime role's grants (`LeveeSchema.Grants`, `dotnet levee db grants`), before the new Hosts start; it adds one function,
  keeping every invitation ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **`LeveeModuleAttribute.Provides` is new:** written by Levee's own packages; an app still never declares a module (LEVEE020; [deploying](docs/deploying.md#from-016-to-017)).
- **A web scaffolded before 0.17.0 adds `Plain` to its layout before pasting the docs' consent refusal page:**
  `[Parameter] public bool Plain { get; set; }` in `Components/Shell.razor`, a form the layout has rendering only where it's
  false; without it the page builds and every refusal is a 500 ([deploying](docs/deploying.md#from-016-to-017)).
- **What a module's Host side declares, called where it isn't referenced, names it (LEVEE235):** a Host or Tool left on
  `Levee.Identity` calling `AddLeveeIdentity`, `MapLeveeIdentity` or `LeveeIdentitySetup` is told to reference
  `Levee.Identity.Host`, beside the compiler's CS1061 or CS0103; the same for `AddLeveeApiKeys` (`Levee.ApiAccess.Host`)
  and `MapLeveeWebhook<TSource>` (`Levee.Inbound.Host`). LEVEE210's Fix for such a module says its Host side takes its
  place there ([deploying](docs/deploying.md#from-016-to-017)).
- **A Tool without `LeveeSchema.Modules(LeveeComposition.Modules)` isn't read for the call:** the Host's start and
  `dotnet levee dev` check the database, so it's refused where the modules aren't installed yet and passes where an
  earlier run installed them ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **Webhooks' schema is at version 2:** run `LeveeSchema.Modules(LeveeComposition.Modules)` as the owner (the Tool's
  owner work does every deploy) before the new Hosts start; it adds a column to the deliveries table, keeping every row ([from 0.16 to 0.17](docs/deploying.md#from-016-to-017)).
- **`WebhookDeliveryState.Unknown` is new:** a `switch` over a delivery's state needs an arm for it ([deploying](docs/deploying.md#from-016-to-017)).
- **A subscription to a write no tenant is ever sent is refused (`webhooks.event_unknown`):** a platform, unscoped,
  parent-level or `Holders = Holders.Any` write's own event. Such a subscription recorded nothing before ([deploying](docs/deploying.md#from-016-to-017)).
- **A webhook delivery operation declaring `Holders = Holders.Any`, or made held to a holder, refuses the start;** it could
  never open its delivery ([deploying](docs/deploying.md#from-016-to-017)).
- **An invitation delivery declared `Idempotency.None` refuses the start,** for `Deliver` and `DeliverToParents`: every
  invitation it would send was refused as it was enqueued ([deploying](docs/deploying.md#from-016-to-017)).

### Levee
- **A holder inside a scope:** `WorkScope.Holder`, an opaque key inside the scope (an app's agent, `agent:{id}`), never part
  of its key. From the caller, `IHeldPrincipal.Holder` (an `IScopedPrincipal`, held to its own scope's key); from the
  input, `IHeldOperation.HolderKey`, for the platform's own work alone (a `SystemPrincipal` or a job it enqueued). A held
  caller outside its own scope's key, at a parent's level, across every scope, or reaching every holder, and an input's
  holder from anyone else, is refused `scope.holder` (`LeveeErrors.HolderElsewhere`)
  ([a holder below the scope](docs/decisions/a-holder-below-the-scope.md),
  [carried wherever the scope goes](docs/decisions/a-holder-carried-wherever-the-scope-goes.md)).
- **`[Operation(..., Holders = Holders.Any)]`:** an operation reaching every holder's rows in its scope, declared, holding
  none of its own; `OperationDescriptor.Holders`.
- **What's kept beside a call is its holder's:** a `[Cached]` read is kept under its holder beside its scope, a shared
  read's too; an idempotency key from two holders is two writes, never one's answer replayed to the other. A held call's
  change signals carry no key, by decision: a sibling watching the scope hears only that something changed.
- **`JobPrincipal` is an `IHeldPrincipal`** (`JobPrincipal.Holder`): an agent's job and process run holding their holder,
  compared by holder as by scope wherever they run, are discarded and cancelled. A job queued before 0.17 runs holding
  none, whatever its operation declares now: one whose operation has since come to reach every holder, or whose input now
  names a holder, is refused `scope.violation` instead of running across holders; one from before targets were kept is held to the
  partition its end names.
- **Manage ≠ use:** a sealed credential, an endpoint's path and an OAuth grant on a held row are sealed under its holder and
  opened only by a call holding it; an operation reaching every holder lists, rotates and disconnects them and opens none,
  refused `Opened by another holder` before anything is sent.
- **`ProductEvent.Holder`:** a held call's events carry its holder, committed from the audit's `holder`, observed from
  what the call held; null holding none and on every record from before 0.17.0
  ([product events](docs/events.md#two-sources)).
- **`OAuthConsentRequest` and `OAuthConsentCallback`:** what a consent's begin answers and its callback's operation carries, in the contract language; `provider.consent_unknown` for a callback no attempt of the caller's waits for.
- **`LeveeOptions.Staff()` moved to `Levee.Identity`.**
- **`IStaff`, `IConsents` and `IAddressHolders` refuse their call with the fix** in a process that doesn't compose the module or
  serve its Host side, where they had no registration.
- **A Host with an inbound source and no inbound module doesn't start;** `IInboundDeliveries` resolves without it, refused
  as it's called, with the reference.
- **A root held by holder (`EnableScopeHolderIsolation`) binds its delivery to the holder of the row it names**
  ([a vendor's delivery bound to a held root](docs/decisions/a-vendors-delivery-bound-to-a-held-root.md)); one held on a
  partition's table is refused at start.
- **`MembershipRoles.Invitations` and `MembershipRoles.ParentInvitations` are removed**, moved to `InvitationOptions`.
- **A write at a parent's level enqueues a module's declared platform job alone, as its declared sender:** invitations' parent
  delivery is the first; any other job from there is refused as before.
- **A key issued for a resource:** `IApiKeys.IssueForAsync(id, holder, access, expiresAt)` issues a key for one of the
  scope's holders (a source, an agent), its caller then that holder: Postgres keeps it to the holder's rows, and its kept
  reads, idempotency keys, records, jobs and sealed credentials are the holder's. Issued by an operation reaching every
  holder (`Holders = Holders.Any`) or by the holder for itself, any other refused `scope.holder`
  ([a key issued for a resource](docs/decisions/a-key-issued-for-a-resource.md)).
- **`ApiKey.Holder`** on a listed key; **`LeveeClaims.Holder`** (`levee_holder`), the claim a held key authenticates with.
- **`IApiKeys` and `IRegisteredClients` without Levee.ApiAccess refuse each call with the reference that composes them,**
  as every module's port does, instead of a container's "Unable to resolve service".
- **`ConnectionInScope` is an `IHeldPrincipal`:** its `Holder` is its root's row's (blank for none), so a delivery to an agent's
  own connection runs as that agent: its writes, kept reads, keys, audit and jobs are the agent's.
- **A `Connect` from settings whose caller holds a holder** is refused before anything's kept: only a root's row names one.
- **The Host side of a module of Levee's own:** a package declaring `[assembly: LeveeModuleHost("<module>")]`, which a
  Host references beside the module, activates with its `Add…` and maps with its `Map…`, each where it declares one; a worker sharing the
  Composition serves none of it ([a module's Host side, its hooks and its jobs](docs/decisions/a-modules-host-side-its-hooks-and-its-jobs.md)).
- **A module's registration takes part in every process that composes it:** its `IAdmission`s, `IOperationOutcome`s and
  hosted services, as any package's.
- **A module of Levee's own, composed by one reference to its package:** the package declares it,
  `[assembly: LeveeModule(...)]`; each composition root's generated `LeveeComposition.Modules` lists those it composes, and
  `AddLeveeOperations` registers each once, after the app's options (`AddLeveeComposition`, the generator's). A module's
  options are its own extension on `LeveeOptions`, delegates included; options for a module the app doesn't compose, a
  second composition on one Host's services, a module two packages declare, or one whose requirement isn't composed
  refuse the start ([a module from a package](docs/decisions/a-module-from-a-package.md)).
- **`[Plan]`, `[PlanLimit]`, `[Flag]`, `[Gated]`, `[TenantSettings]` and `IPlans`:** what an app declares and reads
  where it composes `Levee.Plans`; without it, a gate or a plan's limit refuses the start, and `IPlans` throws with the
  reference to add.
- **`flag.off`:** a new code, `Forbidden`, for an operation behind a flag that's off for its partition.
- **`IWebhooks`, `WebhookSender` and the records they answer:** the port an app's handlers call; refused, naming the package,
  where the app doesn't compose Levee.Webhooks.
- **`LeveeErrors.WebhookEventUnknown` (`webhooks.event_unknown`):** a subscription to a name the catalog doesn't publish to a
  tenant.
- **`LeveeComposedModuleAttribute`, the generator's, names the ports each composed module provides**, which the CLI reads
  from the build.
- **A consent's attempt seals its verifier under the holder its caller held as well as its row's:** an attempt whose
  kept caller holder is changed in place opens no verifier (`provider.credential_unreadable`), as one whose row, scope or
  member changed already didn't.
- **`IConsents.RevokeAsync` needs the person's operation to declare `Effects.Write`.**
- **A source asks for a module that provides `IInboundDeliveries`, not one named `inbound`.**
- **A module is found by the port it provides, not its name:** an invited join, an operation behind a flag or a plan's
  limit, and credential leads each ask for a provider of `IInvitations`, `IPlans` and `IApiKeys`.
- **A dev trace names the holder a call ran as and a client as a client:** `principal.holder` (the app's key, `agent:42`)
  and `kind` `client` or `delegate` ([the decision](docs/decisions/a-trace-names-the-holder-and-the-callers-kind.md)).

### Levee.ApiAccess
- **New:** API keys (`IApiKeys`), registered clients (`IRegisteredClients`) and the app's credential leads, their tables,
  functions and start checks, composed by one reference from the project that declares the app's context.
- **A held call manages its own holder's keys alone,** a call holding none the scope's own keys alone, and one reaching every
  holder all of them; a held call issues no key of the scope's own and registers no client, `scope.holder`, and lists,
  revokes and hands over none.
- **Keys and registered clients are issued, handed over and revoked only by a declared write.**

### Levee.ApiAccess.Host
- **New:** `LeveeApiKeys` and `AddLeveeApiKeys()`, moved from Levee.AspNetCore, namespace `Levee.AspNetCore` kept.
- **A key issued for a holder authenticates with `levee_holder`** beside the claims it had; a key of the scope's own exactly as
  before.

### Levee.AspNetCore
- **`LeveeApiKeys` moved to `Levee.ApiAccess.Host`.**
- **`LeveeConsent.Begin(operation, returnUrl, caller)` and `MapLeveeConsent(callback, finish, caller)`:** the same, in a Host with no web, sent as the browser session's caller.
- **`AddLeveeHostPages(o => o.ConsentRefused<TPage>())`:** a Host part's consent refusal is its own page, as a web's is;
  one that names none keeps Levee's plain text. Levee.AspNetCore references Levee.Pages.
- **`MapLeveeWebhook<TSource>` moved to `Levee.Inbound.Host`.**
- **No `/_levee/dev/hello`:** a webhook's replay and the playground ask the Host to prove it's the run's by a method of
  their own, the webhook's at the Host's root naming no route or connection, the operations' at their own path.
- **A consent's return address is held to the Host's mount**, as in a web.
- **A Host's consent reads the browser's sign-in by a scheme:** `LeveeConsent.Begin(op, returnUrl, scheme, caller)` and
  `MapLeveeConsent(callback, finish, scheme, caller)` read the session `scheme` authenticates and make the caller with
  `caller` (`LeveeIdentitySession.Scheme`, `LeveeSignIn.Principal`). The begin checks its form's antiforgery token for that
  session, so a token rendered after sign-in holds in a Host whose default scheme is the bearer's
  ([decision](docs/decisions/a-hosts-consent-reads-the-sign-in-session.md)).
- **A consent's begin whose form token doesn't hold says so:** logged (`Levee.Consent`, `ConsentFormRefused`, with the
  reason and the Fix) and answered 400 "This form expired. Go back to the page it was on, reload it, and connect again.",
  never a bare 400.
- **The same, in a Host with no web.**

### Levee.Cli
- **`dotnet levee catalog` shows `holders: any`** for an operation reaching every holder (`every holder` in its table),
  and **`dotnet levee diff`** reports a change to it as breaking.
- **`dotnet levee new --api-access`:** the module composed, its leads declared, the Tool and the pipeline fixture writing
  them after the modules.
- **`dotnet levee dev`** writes the declared leads only where the Hosts compose API access, and refuses leads declared
  without it; `db leads` says an app declaring none composes no API access.
- **`dotnet levee dev` makes the drains' role for an app whose Hosts compose the events module**, as MSBuild evaluates their
  references and those of what they reference, where it read `AddLeveeEvents` in the app's sources.
- **`dotnet levee dev`, `generate web` and `diagram` find sign-in by the Host's reference to `Levee.Identity.Host`**: a worker
  composing the module alone signs no one in.
- **The playground calls the operations where the Host put them:** `/ops`, or the path named beside the Host and kept.
- **`dotnet levee dev signin` opens the web's `/sign-in`** unless `--path` names another, as the page's sign-in does.
- **`dotnet levee dev` reads the modules each Host composes from its build:** an app composing one with tables and no
  Tool to install it is refused before a Tool or Host starts, and one whose Tool ran and left a module uninstalled or older than
  its package after, naming each module and its version.
- **`dotnet levee new`'s Tool installs the modules of Levee's own the app composes**, after its migrations, and its
  pipeline fixture passes `LeveeComposition.Modules` to `LeveePostgres`.
- **`dotnet levee dev` finds API access by the port a composed module provides (`IApiKeys`), as the Host's start does,
  never by the module's name:** it writes the declared credential leads, or refuses them, on that.
- **`dotnet levee dev`'s help names `Levee.Identity.Host`** as the reference that gives a web its `Identity:Authority`.
- **`dotnet levee dev trace` and the UI write the caller's holder** (`client agent-1 in acme holding agent:42`).
- **`new --web` and `generate web` write a layout taking `Plain`,** and pass it from the sign-in pages of links alone, as
  the docs' pages do ([the decision](docs/decisions/a-scaffolds-layout-takes-plain.md)).
- **`dotnet levee dev` runs a present Tool however its source installs Levee's modules,** and refuses after it where a
  module is missing or older.

### Levee.EntityFrameworkCore
- **`migrationBuilder.EnableScopeHolderIsolation(table, column)`** (`LeveeSchema.HolderIsolation`), after the table's
  scope's or partition's isolation, and **`e.HasScopeHolderIsolation(c => c.Holder)`** on a mapping, installed by
  `EnableDeclaredIsolation`: a restrictive policy, so a held row is reached only by its holder, compared exactly, or by an
  operation reaching every holder; a row with none by every operation in the scope; an operation with no holder, the
  platform's included, sees no held row. The unit of work sets `levee.holder` and `levee.holders` beside the scope.
- **The Host's start holds each held table** to exactly that policy over exactly one scope's or partition's isolation, a
  table its mapping declares held to having it, and a held aggregate root with parts to a holder that's never null.
- **Sharing a held table** (`ShareAcrossScopes`), or making it the platform's, a partition's read-only rows or a parent's,
  fails its migration; isolating its scope again keeps the holder.
- **The audit, billed sends and once markers carry `holder` and `every_holder`;** the app's role reads a held call's record
  as its holder, a drain's role reads them all. A once marker and a vendor's idempotency key are a holder's own.
- **A long step's handover reads a held table** as its process's holder, and **an OAuth grant's table may be held by holder.**
- **`LeveeOwner.AcrossScopesAsync` reaches every holder's rows,** and a founding refuses a partition whose only rows are held.
- **Every owner's step takes the credential leads' lock first, then the modules', then its DDL:** `LeveeSchema.Upgrade`,
  `LeveeSchema.Modules`, `LeveeSchema.CredentialLeads` and `LeveeOwner.AdoptClientAsync`, so none waits on another in turn.
- **`LeveeSchema.Modules` is one statement**, holding its locks to its end wherever it runs.
- **`LeveeSchema.CredentialLeads` installs API access where it isn't at this release**, so a migration from before the
  module keeps working; refused where a newer release installed it. On a schema from before 0.17.0 (a 0.16 migration
  rotating the leads, still pending when the packages move, which EF runs before the release's upgrade) it writes the
  leads as 0.16 did, and the deploy's modules step installs API access over them.
- **`levee_oauth_attempt`:** a consent's attempt kept with its grant, reached through Levee's writers alone; a disconnect or the row's retirement ends it.
- **A module of Levee's own declares the tables a drain's role reaches**, with what it may do on each, recorded at its install
  (`levee_module_table`): `LeveeSchema.DrainGrants` grants them after its reset and refuses a role that holds more of them
  through any grant, an update of a drain's rejection reached through PUBLIC included.
- **`LeveeSchema.Upgrade` no longer makes the drains' tables:** the events module does.
- **`LeveeSchema.ReplayRejected`** keeps a request where the installation keeps rejections from before the module, and asks
  nothing where it keeps none, so an app's migration calling it replays on an empty database.
- **Staff are no longer core's:** `LeveeSchema.Upgrade` makes no staff tables, `LeveeSchema.Grants` grants their functions as
  the module's, and the Host's start asks of them what it asks of every composed module.
- **`LeveeOwner.AdoptClientAsync` asks the identity provider's store** whether the id, or its tokens' subject, is already its own.
- **`LeveeSchema.Upgrade` no longer makes the inbox, and `LeveeSchema.Grants` no longer grants its functions:** the inbound
  module does both.
- **`LeveeSchema.Create` and `Upgrade` no longer install invitations:** founding and a parent's membership stay core's;
  `LeveeSchema.Grants` grants a composed module's invitation functions from its install's record.
- **API access's schema, version 2:** `levee_api_key.holder`, and the key functions held to the transaction's holder;
  `LeveeSchema.CredentialLeads` installs it over version 1. 0.16's `levee_api_key_issue` and `levee_api_key_resolve` are kept,
  for keys of a scope's own alone.
- **`LeveeSchema.Modules(modules, schema)`:** the composed modules' part of the database, after Levee's own, in the order
  they follow one another, one batch under one lock; refused before it changes anything where an installed module is
  newer than its package, or Levee's schema records no modules. `LeveeSchema.Grants` and `LeveeSchema.DrainGrants` grant
  each role the functions its modules declare, after its reset.
- **A Host composing a module of Levee's own starts only where the database holds it:** installed, at its package's
  version or later, its functions granted to the app's role, and what the module checks of its own part.
- **The audit's writer says, for its transaction alone, the name the write's own event is published under**
  (`levee.audit_event`), never kept on the record.
- **`levee_oauth_attempt_finish` answers whether another transaction held the attempt.** `LeveeSchema.Upgrade`
  recreates the function; no schema version changes.
- **Memberships, a parent named by the platform, partition claims and signals hold the declared write:** an External-only
  operation's grant, revoke, founding, claim or signal is refused, as a read's was.

### Levee.Events
- **A drain reads the audit's `holder`,** and a schema not yet upgraded drains as before, every holder null.
- **The events module:** each drain declared where the app composes (`EventsOptions.Drain`), its committed side an Oxbow
  periodic job scheduled where the process adds Levee's jobs and works a queue, its observed side in every process composing
  it; its tables installed by `LeveeSchema.Modules` ([product events](docs/events.md)).
- **A drain's role checked as the Host starts:** asked as itself for the drains' grants (the schema, the audit's reads and
  its own policy on each, none restrictive narrowing it, the events module's tables, privilege by privilege, and its replay's functions); refused with
  the Tool's step (`LeveeSchema.Roles(..., drain)`, `LeveeSchema.DrainGrants(drain)` after Levee's grants) and the
  fixture's option ([decision](docs/decisions/a-drains-role-composed-by-the-fixture-and-checked-at-start.md)).

### Levee.Http
- **`AuthorizationCode<TClient>.BeginAsync(grant)` and `FinishAsync(callback)`:** Levee makes the authorization request (state, PKCE `S256`), keeps the attempt with the grant, its verifier sealed under the holder's purpose, and finishes it once, as the member who began it.
- **`AuthorizationCodeClient(authorizeEndpoint, tokenEndpoint, clientId, clientSecret, redirectUri)`, `AuthorizationCodeOptions.Scope`, `.Parameters`, `.AttemptLifetime`:** the vendor's authorization endpoint, scope as it spells it and its own parameters (Google's `access_type=offline`, Linear's `actor=app`); two providers' callbacks sharing a path are refused at start.
- **A send reaching every holder (`Holders.Any`) has a vendor key of its own:** apart from one holding none and from
  each holder's, as its once marker is, so an unheld send and an every-holder send in one scope under one send id are two
  acts at the vendor. A send holding none keeps the key it always had.
- **A callback that comes while a later begin of its connection is still in flight is `store.unavailable`, not
  `provider.consent_unknown`:** nothing is spent, and the browser's consent cookie is kept. If that begin rolls back,
  the same callback still finishes. If it commits, the callback is then `provider.consent_unknown`, as before.
- **A consent's finish reads its attempt as its caller's:** under the caller's cancellation and its job's deadline,
  rechecked before the code is spent, so a caller that leaves or runs out first spends nothing; a lookup the store didn't
  answer in time is `store.unavailable` with nothing spent, not an exception. Once the code is being spent, the spend and
  the exchange still run whatever the caller does, and a spend the store didn't answer is `provider.unavailable`.
- **A captured delivery to a tenant's endpoint is one per endpoint:** keyed by the vendor key and the endpoint's row, so two
  endpoints sent one event are two in the inbox.

### Levee.Identity
- **Key routing and the token endpoint read API access through Levee's core:** where the app doesn't compose it, a
  registered client's copy is no one's and its token isn't live.
- **New, the module `identity`:** the platform's staff (`o.Staff()`, `IStaff`'s store and its tables) and where a supplied
  scheme's secret is sealed (`AddLeveeSchemeSecrets`, now `LeveeSchemeSecrets`), composed by one reference from the project
  that declares the app's context.
- **Everything else moved to `Levee.Identity.Host`**, namespace kept.
- **A guest's move and a first sign-in's provisioning run holding none:** an operation for either that would hold a holder
  (`IHeldOperation`) or reach every holder (`Holders.Any`) is refused (`scope.violation`) before its handler, since the
  claim that records it is read back holding none. Before, one that committed under a holder could read as never sent
  after a restart.
- **Staff are granted and revoked only by the platform's declared write.**

### Levee.Identity.Host
- **New: sign-in's Host side** (`[assembly: LeveeModuleHost("identity")]`): `AddLeveeIdentity`, `MapLeveeIdentity`, the pages,
  OpenIddict's server and validation, the stores and `LeveeIdentitySetup`, moved from `Levee.Identity`.
- **A Host activating it without composing the module doesn't start**, with the reference to add.
- **The identity store answers the owner's adoption** (`identity.levee_client_held`, made by `LeveeIdentitySetup.MigrateAsync`),
  so Levee's core reads none of its tables.
- **A bearer token is routed to a scheme the Host activates beside it as that scheme declares** (`AddLeveeApiKeys`), never by
  its name.
- **`LeveeIdentityOptions.Pages` (`LeveeIdentityPageComponents`):** each sign-in page the app renders itself, its own
  component given what the page says (`LoginState`, `CodeState`, `RegisterState`, `PasskeysState`, `PasswordState`,
  `ExternalLoginState`, `LoginsState`, `LogoutState`, `LockoutState`, `AccessDeniedState`, `SignedOutState`,
  `ConsentState`, `ConsentsState`, `DeviceState`, `ProviderErrorState`) and each form as a `PostTarget`; `<PasskeyScript />`
  runs a passkey's ceremony from anywhere on the page. A page not named is Levee's plain one.
- **A consent's answer leaves out the antiforgery token under the name the Host configured,** not only the default's, when
  it's compared with the request it answers and when an expired sign-in sends it back to sign in.
- **`LeveeIdentityPaths.DevSignIn`:** where Levee's dev provider asks who signs in under `dotnet levee dev`, `/dev/sign-in`
  unless moved ([decision](docs/decisions/every-route-0-17-maps-at-the-apps-path.md)).
- **`LeveeIdentitySession.Scheme`:** Identity's cookie, held as a sign-in is (its stamp now, not locked out, not a guest's
  account), in a person's token's claims (`sub`, `levee_caller`, the sign-in's `sid`), for a route of the Host's own: a
  consent's begin and callback, and the page with its form (`RequireAuthorization` naming the scheme).
- **A passkey's account registered by a code on the app's own Register page is offered its passkey and goes on:** the
  code's form asks for the offer as Levee's page does, and the app's Passkeys page posts the offer's proof back, so adding
  the passkey goes on to where the person was going.
- **An expired form on the app's own Register page is that page again,** marked expired, its return kept, as Levee's is.
- **`PasskeysState.SignInAgain`:** a registration's offer opened after another account signed in on the browser says so
  (`Error`) and offers only signing in again; `Add` is null and no passkey is listed then.
- **A passkey's options asked by `<PasskeyScript />` with an expired token are answered "This page expired. Reload it and
  try again.",** never a page shown again where the script reads JSON.

### Levee.Inbound
- **New:** the inbox, its polls and held sockets, each delivery's processing and replay, their tables, functions, jobs and
  start checks, composed by one reference from the project that declares the app's context.
- **Brings `Oxbow.DataProtection`** at the version of Oxbow it takes; the sealing check names `AddArgsEncryption(...)` alone
  ([decision](docs/decisions/inbound-brings-its-args-protectors-package.md)).
- **A root held by holder** (`EnableScopeHolderIsolation` over `EnableScopeIsolation`) is a connection like any other: each
  delivery, poll cursor and socket claim is its row's holder's, the same event id for two agents two deliveries, its keys
  opened only as that holder, and a row given to another agent another connection. `IInboundDeliveries` lists and replays a
  held delivery to its holder, or an operation reaching every holder, alone. A row given back to an agent it had before is that
  agent's connection again; a different account is a new row. A held root over a partition's isolation doesn't start.
- **A delivery is replayed only by a declared write.**
- **A held root's page, socket envelope and credential are kept only under the holder its table is held by as they're
  kept:** a holder moved to another column since the root was proven keeps nothing.
- **A held connection's namespace names its holder by digest:** its SHA-256 in hex, so a holder of any length keeps its
  deliveries, cursor and claim under the inbox's unique indexes, where a long one made its delivery unkeepable. The receipt keeps
  the holder itself.
- **A poll's page is kept under the child table's policies as they are:** the table is held against a change to them before
  it's proven, so holding it by holder while a page is kept never reads a sibling's child as agent 7's.
- **A sibling's or another owner's child, held by another transaction, holds back no poll:** a page's lock takes only the rows
  that can fit its connection's binding.
- **An inbox whose `bound_holder` was changed by hand doesn't start:** the start check names the column's shape (not `text`, or
  `not null`), where every unheld webhook was answered 503; reinstalling the module puts it back.

### Levee.Inbound.Host
- **New:** `MapLeveeWebhook<TSource>(pattern)` and `(pattern, root)`, moved from Levee.AspNetCore, namespace `Levee.AspNetCore` kept.
- **A webhook's route is left to routing, never compared as the Host starts**
  ([decision](docs/decisions/one-check-for-every-route-levee-maps.md)): it names `{connection}`, so it's never the literal
  path the startup check compares. One mapped where the operations' `POST {name}` takes the same requests
  (`/ops/{connection}` beside the operations at `/ops`) is answered ambiguous at its first delivery: map it apart, as
  `/webhooks/<vendor>/{connection}`.

### Levee.Invitations
- **The package:** `IInvitations` on its tables, an invitation's acceptance by the invitee's joining write, what's pending to
  a person read in the statement that reads their memberships, and each invitation's delivery through the app's operation,
  `o.Invitations(i => i.Deliver(...).DeliverToParents(...))`
  ([invitations, a module of Levee's own](docs/decisions/invitations-a-module-of-levees-own.md)).
- **An invitation is made, revoked and declined only by a declared write,** at a partition, at a named parent, or by the
  person.
- **What's pending to a person is read through one function of a fixed shape,** in the statement that reads their
  memberships, a parent's invitations only where the caller may read parent memberships.
- **A delivery no job may run refuses the start.**

### Levee.Oxbow
- **A job carries its holder;** the queue's guard holds it to the transaction's caller (`levee.caller_holder`). A job queued
  before 0.17 is cancelled by a caller holding none, or one reaching every holder: an agent's key is answered `None` for it.
- **`AddLeveeEvents` and `LeveeEventOptions` are gone:** they're the events module's (`Levee.Events`).
- **`AddLeveeJobs` registers no inbound worker or schedule of its own:** the inbound module's, wherever it's composed.
- **A module's work on the queue is registered at Oxbow's builder with Levee's own**, wherever `AddLeveeJobs` runs and
  whichever of it and the composition comes first: its workers, its queued jobs, and periodic ones scheduled only where
  the process works a queue.
- **`IJobs.EnqueueAsync` and `IJobs.StartAsync` need the enqueuing operation to declare `Effects.Write`:** an External-only
  handler's enqueue is thrown with its fix after the caller's own refusals, as a cancel already was, and so is a job it
  inserts straight through Oxbow's client; a read's enqueue is answered `effects.undeclared` as before.
- **Levee's upkeep, the inbox's settling and the webhooks' sending go on the first worked queue no held socket's holders
  occupy;** a process working only holders' queues takes the first of their sources' delivery queues.

### Levee.Pages
- **`ConsentRefusedState` and `ConsentRefusal`:** a consent's refusal as the app's page says it: why (`SignInRequired`,
  `FormExpired`, `NotBegun`, `NotThisBrowsers`, `NotFinished`), the way back (`Back`), whether the same address may finish
  yet (`Retryable`) and the trace; never the callback's code or state.
- **New:** `LeveePage<TState>`, `PostTarget` and `<PostForm>`, the page a person reads as the app's own component, shared by
  Levee.Web's sign-in and Levee.Identity.Host's pages without either's build.

### Levee.Plans
- **New: what the platform decides for each tenant, as a module of Levee's own:** referenced from the Adapter project that
  declares the app's context, it keeps a partition's plan, its flags and its settings in three tables each partition
  reads and only a platform operation writes, read in the operation's own transaction through `IPlans`
  ([Plans, flags and settings per tenant](docs/plans.md),
  [the decision](docs/decisions/a-tenants-plan-its-flags-its-limits-and-its-settings.md)).
- **`[Gated(typeof(<YourFlag>))]` on an operation:** refused `flag.off` before its handler, and left out of the
  partition's listings, where its flag is off.
- **`[PlanLimit("<your.quota>", <YourLimit>)]` on a plan:** a quota counted by scope holds each partition on it to that
  limit in place of its own.
- **The guide says what a partition on a plan no `[Plan]` declares fails:** what reads its plan (`IPlans`' plan and flag
  reads, a gate, a quota by scope, a listing holding a gated operation). Its settings, and an operation reading none of these, still run.
- **`IPlans`' writes need a platform operation declaring `Effects.Write`.**

### Levee.Testing
- **`LeveePostgresOptions.CredentialLeads`:** the app's leads, written after `Modules` and before the grants.
- **The drains' role composed with the modules:** `LeveePostgres.StartAsync` makes and grants it where `Modules` hold one a
  drain reads, `drain` unless `DrainRole` names another, refused where it's the fixture's app or jobs role.
- **A signed send read in a test:** `VendorSend.Header` reads a signed send's `webhook-id`, `webhook-timestamp` and
  `webhook-signature`, and `VendorSend.Bytes` is the body exactly as sent, so a test verifies a Standard Webhooks
  signature as the tenant's receiver does ([decision](docs/decisions/a-signed-sends-headers-read-in-a-test.md)).
- **`InboundCallers.InScope(source, table, connection, scope, holder)`:** a held connection's caller, for a test of the
  operations its deliveries send.
- **`LeveePostgresOptions.Modules`:** the modules the app composes, installed after `Sql` and before the grants, as the
  owner's deploy step installs them.

### Levee.Web
- **`LeveeConsent.Begin(operation, returnUrl)` and `MapLeveeConsent(callback, finish)`:** the browser bound to the attempt by a cookie, its `state` compared in constant time at the callback, and sent back to a local address alone.
- **`LeveeWebPages.ConsentRefused<TPage>()`:** each refusal of a consent's begin or callback a browser reads is the web's
  page, at the refusal's status, `no-store` and `Referrer-Policy: no-referrer`; a request that doesn't ask for HTML gets
  the plain text it had.
- **A consent's return address is held to the web's mount**, as its sign-in's is.
- **A consent's begin whose form token doesn't hold says so,** as a Host's does: logged (`ConsentFormRefused`) and answered
  400 with the same text, never a bare 400.
- **Two consents begun in one browser each come back:** the consent cookie is the attempt's own, named by a digest of
  its `state`, so a second begin (another connection, another tab) no longer replaces the first's and refuses its
  callback; a finish forgets only its own attempt's cookie. A store that didn't answer (`store.unavailable`) keeps the
  cookie for the same link, as a key ring that didn't already did.

### Levee.Webhooks
- **The package:** a tenant's endpoints subscribed to the catalog's events through `IWebhooks`, each delivery recorded by a
  trigger on the audit in the write's own transaction and sent after it commits by a periodic job through the app's delivery
  operation, `o.Webhooks(w => w.Deliver(due => new <YourDeliverWebhook>(due.Delivery, due.Scope)))`: signed as Standard
  Webhooks by the endpoint's own rotating secret, retried, logged, replayed, a failing endpoint turned off, and a private
  address refused; a tenant's endpoints are its whole scope's, so a holder inside it manages none and its writes record
  nothing ([outbound webhooks, a module of Levee's own](docs/decisions/outbound-webhooks-a-module-of-levees-own.md)).
- **A delivery the app's `Deliver(due => ...)` throws on is an attempt never sent:** recorded as `webhooks.unsent`,
  counted toward `Attempts` (never toward turning its endpoint off), its exception logged, and the run goes on to the next
  delivery due. It used to end the run and be claimed again after its lease, forever, with no attempt counted.
- **An endpoint is changed and a delivery replayed only by a declared write;** the delivery operation still sends
  External-only.
- **A delivery under `dotnet levee dev` lands in the inbox** (`dotnet levee dev inbox --channel webhook`), to the endpoint's
  origin alone, never sent; each endpoint's its own ([the decision](docs/decisions/a-tenants-webhook-lands-in-the-dev-inbox.md)).
- **An app that takes `IWebhooks` and declares no delivery operation refuses to start,** naming what takes it, instead of
  answering its first subscription a 500 ([the decision](docs/decisions/webhooks-taken-with-no-delivery-refuse-the-start.md)).
- **A replay asked for while an attempt is on the wire waits for it:** that attempt is recorded, then the delivery is sent
  again with its whole budget; so is one whose sender was lost, once its lease lapses.
- **The audit's trigger is held as the module makes it:** a replica-only, conditional, deferred or otherwise different
  trigger by the same name refuses the start.
- **A delivery in a state this release doesn't know is listed `Unknown`,** not pending.

### Levee.Analyzers
- **[LEVEE215](docs/rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations):** an input naming its
  holder (`IHeldOperation`) on an operation a client can call fails the build; it's `Internal = true`, or the holder is
  the caller's.
- **LEVEE004 refuses setting `levee.holder`, `levee.holders` or `levee.caller_holder` by hand,** and the app's SQL calling
  `levee_billed_send_*` or `levee_oauth_*`.
- **LEVEE196** takes an activation on `AuthenticationBuilder`, holds a Host side with no endpoint to its activation alone,
  and takes a generic mapping (`MapLeveeWebhook<TSource>`), its Fix naming the type as a placeholder.
- **LEVEE250, LEVEE251, LEVEE252:** an authorization request, a PKCE verifier or a consent's callback of the app's own.
- **[LEVEE039](docs/rules.md#levee039-a-setting-is-read-from-its-record-never-by-name)** takes Levee's options, a module's among
  them, as what the app composes with.
- **A web may reference Levee.Pages** (LEVEE008), which Levee.Web brings.
- **LEVEE235:** an accepting write (`Joins = Join.Invited`) composed without Levee.Invitations.
- **LEVEE044: a client's record may take `string Holder`,** as an `IHeldPrincipal`, its `ScopeKey` and `Holder` the positional
  parameters' own; the generated mapping makes it from a key's holder, `""` for none, and makes no caller of a held key for a
  record that doesn't take one, or for any other kind. An `IHeldPrincipal` record that doesn't take it is refused.
- **LEVEE004 refuses the app's SQL calling `levee_api_key_*` and `levee_registered_client_*`,** and a call to any of Levee's
  guarded functions from an `insert`, `update`, `delete` or `merge` as from a query.
- **LEVEE235 covers what a module of Levee's own provides:** an invited join, a port taken where no module composed
  provides it, and a module's options (`o.Webhooks(...)`, `o.Events(...)`, `o.Invitations(...)`, `o.Staff()`) configured
  without its package, beside the compiler's CS1061.
- **LEVEE216:** a handler of a `Holders = Holders.Any` operation handing a credential it read from a row to a `[Port]`, to
  `ProviderCredential` or to `ICredentialHandover` fails the build; Levee refused that send as it ran.
- **LEVEE023 no longer says a key is put on a request it doesn't send** where the send didn't bind (CS0411).
- **LEVEE002** refuses the Host side of a module of Levee's own referenced by anything but a Host or its Tool.
- **LEVEE196** holds a Host referencing a module's Host side to calling its mapping and its activation, each where it
  declares one; **LEVEE198** to composing its module.
- **[LEVEE210](docs/rules.md#levee210-a-module-of-levees-own-is-referenced-where-the-apps-context-is):** a composition
  root composing a module of Levee's own with tables that the project declaring the app's context doesn't reference
  fails the build: the Tool, which composes through that project, wouldn't install it.
- **LEVEE020 holds a module of Levee's own to the generator:** making one, calling `AddLeveeComposition`, or writing
  `[assembly: LeveeModule]`, `LeveeComposedModule` or `LeveeComposesModule` in the app's code is refused.
- **LEVEE240:** a plan, a flag and a tenant's settings are public sealed records declared beside the operations, named
  by their type wherever a gate, a plan or `IPlans` names one.
- **LEVEE004 refuses the app's SQL calling webhooks' functions** (`levee_webhook_*`).
- **LEVEE250 reads a query builder's values as the app's:** a value handed to `AddQueryString`, `QueryString.Create`,
  `QueryBuilder` or a `KeyValuePair` is encoded, so `AddQueryString("/docs", "q", "code_challenge=example")` builds, as a
  search for the term; the term as a query's name, or in the URL a builder starts from, is still refused.
- **LEVEE235 asks for a module providing `IInvitations`,** so a module of another name providing it composes an invited join.
- **LEVEE004 names a tenant's webhooks (`levee_webhook_*`) and its fix, `IWebhooks`.**

### Docs
- **[A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope)** and **[jobs](docs/jobs.md#an-operation-as-a-job)**:
  what follows the holder.
- [A user's consent](docs/connections.md#a-users-consent): the refusal's page, in a web and a Host; the begin's route
  marked `.DisableAntiforgery()`. The every-route decision's last "Not yet" is built for a consent, the dev picker kept
  Levee's.
- **[Product events' drains as a module of Levee's own](docs/decisions/product-events-drains-as-a-module.md).**
- [A page of the app's own](docs/sign-in.md#a-page-of-the-apps-own) in Sign-in.
- **[A vendor's deliveries as a module of Levee's own](docs/decisions/a-vendors-deliveries-as-a-module.md)**, with what binding
  a delivery to a held root takes next.
- **[A key issued for a resource](docs/sign-in.md#a-key-issued-for-a-resource).**
- **Consent in a Host:** the `consent-host` snippet maps the form's page, the begin and the callback by the session's
  scheme; both consent snippets write the return from `PathBase`, so under a mount the browser comes back to its page
  ([connections](docs/connections.md#a-users-consent)).
- **What composing drains asks** ([Product events](docs/events.md#product-analytics)), the docs' Tool making and granting
  the drains' role ([the Tool, whole](docs/postgres.md#the-tool-whole)), and the fixture's `Modules` and `DrainRole`
  ([Testing](docs/testing.md#what-the-database-holds)).
- **A signature verified by hand in a test** ([Webhooks](docs/webhooks.md#testing-it)).
- **What a vendor's source takes, and why each is the app's** ([A vendor's deliveries](docs/inbound.md#you-write)).
- **[An agent's own connection](docs/inbound.md#an-agents-own-connection)** in the inbound guide.
- **[A module of Levee's own](docs/modules.md#a-module-of-levees-own)**, its decision, and `docs/module-capabilities.md`:
  each feature 0.17 may move into a module, mapped to the module system's capabilities, and the gaps each wave closes.
- **[Plans, flags and settings per tenant](docs/plans.md):** a new guide.
- **[Outbound webhooks](docs/webhooks.md):** the guide.
- **Known limits:** a holder's length in the ledgers' keys ([Operations](docs/operations.md#known-limits)).
- **[From 0.16 to 0.17](docs/deploying.md#from-016-to-017):** the packages each feature takes, what the build and a
  Host's start refuse, the release's migration, the Tool's order (migrations, modules, leads, grants, sign-in's store),
  the queue's workers rolled first, and an existing inbound root held in a deploy of its own.
- **[A module of Levee's own](docs/modules.md#a-module-of-levees-own) lists every module,** its schema's version, its Host
  side and what a Host calls of it, generated from the packages; a Host side is activated and mapped where it declares
  each, and the Tool may reference one for the module's owner verbs.
- **Sign-in's Host side is named where it's meant:** the Tool's store setup, a Host's health checks, and a web given the
  provider's authority.
- **The package tables and the API page list the packages in one order**: core, the modules, their Host sides, the other
  libraries, then the tool, by name in each.
- **[An agent's own connection](docs/inbound.md#an-agents-own-connection):** a row given back to an agent it had before is that
  agent's connection again; a different account is a new row. A source switched from settings named by Guids ends its pending
  deliveries `inbound.attempts_spent`. A held root is read in three snapshots as it's accepted.
- **A module's work on the queue, as it runs:** Oxbow works a module's jobs as the jobs login, and its worker's database
  work runs as the app's role in a unit of Levee's own; the app's role enqueues only Levee's kinds
  ([a module's Host side, its hooks and its jobs](docs/decisions/a-modules-host-side-its-hooks-and-its-jobs.md)).
- **[Roadmap](docs/roadmap.md):** 0.17.0 adds what's inside a project held as the project is: a holder below the scope,
  a user's consent begun by Levee, and a credential issued as a resource. Its section is the release's scope: which of
  Levee's features leave core for modules (product events' drains, API access, invitations, a vendor's deliveries,
  Levee.Identity), which stay and why, and the new modules (outbound webhooks; settings, flags and plans).
- **[Developing locally](docs/dev.md#trace), [Outbound webhooks](docs/webhooks.md):** the caller's kind and holder in a
  trace; a webhook in the inbox; the start refused without a delivery.

### Repository
- **The capability graph (`docs/module-capabilities.md`) is 0.17.0's:** its modules' facts generated from their packages'
  metadata, each module's shipped mechanism apart from the baseline that kept the rest in core, and each gap built,
  decided or linked to where it is.
- **The lists a new project was added to by hand are generated:** `Levee.slnx`, the package tables, the API page's
  packages and CI's test steps are rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests` from what each
  project declares (a test project's job is its `<LeveeTestLane>`), and the CLI's brief and the Docs tests' references
  find every package themselves; a conflict between two branches adding a project is resolved by regenerating.
- **CI runs every suite on each Postgres version it tests with that version named**, where the integration and Sample
  suites weren't told it.
- **The SQL-state inventory sees every module Levee ships**, loaded by name, and reads a raised state however its SQL
  spells `ERRCODE`.
- **Levee.Identity.Host's sources have a folder per concern:** `Setup/` (the Tool's owner work), `Store/` (its contexts,
  the identity login's connections, readiness and the sweep), `SignIn/`, `Provider/` (the OpenIddict server's own, whatever
  the client), `Guests/`, `Sessions/`, `ThirdParty/` (consent-based clients), `Schemes/` and `Dev/`, with registration at
  the root. Moved only: namespaces and migration ids are unchanged, `Areas/Identity/Pages` and `Migrations/` stay where they
  were, and the built assembly's types, attributes and IL are the same.
- **A module's queued and periodic jobs are proven run end to end** under the real roles, beside a process that only
  enqueues; **`dev`'s module discovery is proven against a built Host**.
- **What each module and Host side binds of Levee's internals is listed beside it** (`src/<Package>/InternalsReached.txt`):
  generated from its source as its build compiled it, constants the compiler inlines and generated pages included, held by
  a test and rewritten by `LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests`, so a change to a module's reach is a
  diff. Packable libraries record their compile under `obj/` for it.
- **CI names each test as it finishes, and stops a suite in which no test starts or finishes for ten minutes**, naming the
  tests still running, where a hang sat silent until the job timed out.
- **An installation of 0.16.0 is upgraded from in the tests:** its schema and grants as its own CLI prints them.
