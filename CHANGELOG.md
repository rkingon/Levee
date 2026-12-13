# Changelog

## 0.14.0 (2026-12-12)

What an app builds that Levee doesn't first-party, built as a module of its own and composed by one reference: its tables in the app's one context with their isolation and aggregate holds installed by a normal migration, its grants composed into the app's policy, its start checks and brief entries beside Levee's, its pages and callbacks a Host part the Host maps, and a web sending its operations beside the app's. Sign-in gains the seams a tenant's single sign-on builds on: providers the app supplies as it runs, a tenant's own confidential provider with its secret sealed and its reads held to that tenant, vouching judged per tenant domain, an address routed to its provider wherever a code would be issued, and a first sign-in that provisions the account once and for good. A Host answers liveness and readiness and emits the measures an operator watches; LEVEE178 and a third-party client's delegate record are judged by what a mapping can return; a call sent from inside another waits on a lock for a bounded time; a rendered region is refreshed on purpose; and a new fragment is served under hot reload.

**Upgrading:**

- **An app's own `MapHealthChecks` now runs Levee's checks too**: Levee.EntityFrameworkCore, Levee.Oxbow and
  Levee.Identity register theirs with ASP.NET Core's health checks as they're added, so an endpoint the app already maps
  answers Unhealthy (503) while a role the Host connects as can't reach the database. Map
  `app.MapLeveeHealth().AllowAnonymous()` in its place ([a Host's health](docs/deploying.md#a-hosts-health)).
- **`levee.operation.duration` gains `levee.entry`, and `levee.read_cache` on a `[Cached]` read** (with
  `levee.handler.ran` on a miss): a dashboard or alert that matches its series by an exact tag set splits by them; one that
  sums over them reads what it did.
- **The app's context is registered scoped, refused at start otherwise:** `AddLeveePostgres<T>()` registers `DbContext` as
  the scope's own `T`, which a transient `T` would make a second instance the unit of work never commits. Register it with
  `AddDbContext<T>(...)` and no `contextLifetime` argument.
- **Every `HxRegion` but a pushed one writes `levee:refresh consume` into its `hx-trigger`**, and a plain
  `Rendered="true"` region now writes `hx-get` with that as its one trigger (a click inside still fetches nothing). A
  test asserting a region's exact markup changes with it.
- **A Host or test that takes third-party clients and maps its tokens by its `[SignedIn]` records, with none a delegate's
  and its mapping (the generated one, or one that can return no delegate) unable to make one, fails to build
  ([LEVEE180](docs/rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks))**, where its start refused it.
  A Host that makes its delegates in a mapping of its own now starts.
- **LEVEE178 refuses more:** a mapping that can return no guest (a fixture's anonymous-only delegate,
  `LeveeSignIn.Principal(user) as Member`), a fixture's mapping read and never handed on, and `Guests(...)` called in a
  Composition's or TestSupport's setup that the Host or test calls.
- **A migration of the Users store, `identity.levee_provisionings`:** `LeveeIdentitySetup.MigrateAsync` adds it; the
  identity role's grants cover it as they do every table of the schema.
- **A confirmed phone number held in another form than a code's** (`+` and its digits) no longer counts as a way in when
  a passkey or login is removed, since a code to it can't find its account: an existing account whose only other way
  in is such a number can no longer remove its last passkey or login.
- **The sign-in pages offer only the external schemes added at start, and those a source supplies:** one added to
  ASP.NET's `IAuthenticationSchemeProvider` as the app runs is no longer offered or challenged by Login, Logins or
  ExternalLogin. Its people's logins are kept in three steps, never by supplying its old name, which the source is refused
  (its logins hold it with no issuer bound): add it at start under that name and the issuer its logins were made at,
  called back outside `/signin-external/`, its discovery document refused unless it names that issuer before any endpoint
  or key of it is used (the token endpoint is where its client secret goes), and its tokens held to that issuer by an
  ordinal `IssuerValidator` (`ValidIssuer` alone also takes whatever issuer the provider's discovery names); supply the tenant's provider under a new name, which each person adds on the
  Logins page while signed in by the old; take the old out once each has signed in by the new
  ([A scheme 0.13.1 added as the app ran](docs/sign-in.md#a-scheme-0131-added-as-the-app-ran)).
- **A migration of the Users store, `identity.levee_external_schemes`:** `LeveeIdentitySetup.MigrateAsync` adds it, and
  `LeveeIdentitySetup.Grants(<identity-role>)`, run after it as the Tool runs every deploy, grants it to the identity role
  alone.
- **A web that references more than one Contracts project (the app's and a module's) types its client by
  `LeveeWebCatalog.Catalog`, refused otherwise (LEVEE188):** write `using Levee.Generated;` and
  `services.AddLeveeClient(LeveeWebCatalog.Catalog, http => ...)` in place of one Contracts project's
  `LeveeCatalog.Catalog`; a shared Web project that registers the client takes the catalog as a parameter, each web
  passing its own. A web referencing one Contracts project may keep its registration; `generate web` now writes the new one.
- **A call sent from inside another's handler or check waits on a lock at most 5s** (or the session's shorter
  `lock_timeout`), then fails `store.contention`, transient, where it used to wait. A call nothing sent waits as before.

### Levee
- **What an operator watches, on Levee's meter:** `levee.operation.duration` by how each call came (`levee.entry`: a
  job's calls and their failures apart from a request's) and a kept read's `hit` or `miss`; `levee.quota.calls`, each
  take of a quota (`counted`, `exceeded`, `uncounted`, `failed`); `levee.read_cache.writes`, what the store took of each
  fill. Every tag a name the app declares or one of a fixed set, never a tenant, caller, key or input.
- **A module's grants, composed into the app's one policy:** an `IAccessGrants` in a module's Application, composed with
  it by its generated registration, answers who may run its operations, for the access words they alone declare; the dispatcher asks it for those words before the app's
  `IAccessPolicy`, which reads its answer as `AccessRequest.ModuleGranted` and still decides every call. The app accepts
  what its modules grant with one arm, `_ when request.ModuleGranted => null`, below what it refuses whatever a module
  grants. Resolving the dispatcher refuses a grant answering a word an operation it doesn't handle declares, one two grants
  answer, or one no operation declares. Scope, a credential's words, a member's role, the admissions, a job's enqueue and
  run and a stream's recheck hold as before ([Security](docs/security.md#a-modules-grants)).
- **A stream's recheck refuses a caller held to a parent, as its opening does:** the same subject, now an
  `IParentScopedPrincipal`, no longer keeps open a stream it couldn't open.
- **`IStartCheck` and `StartProblem(wrong, fix)`:** a check of the app's own, or a module's, refusing a Host set up
  wrong as it starts, in Levee's voice (`<what's wrong> Fix: <what to write>`, both required). Composed with its project in
  Application or Adapters, elsewhere registered where the part composes (`services.AddScoped<IStartCheck, YourCheck>()`),
  and run by the start-check runner `AddLeveePostgres` installs, after
  Levee's gating checks, in the same refusal ([Deploying](docs/deploying.md#a-start-check-of-the-apps-own)).
- **`[Brief]` is public:** the app's own shape for a need, on the type it's written with, its `Doc` a file in the app.
- **A tenant's own sign-in provider is named by its partition and its row (`SchemeName`):** `SchemeName.Of(tenant, id)`
  writes `<partition>.<id>`, and `SchemeName.PartitionOf` and `ProviderOf` read it back, for an operation's `ScopeKey` and
  its handler, in Contracts and Application alike.
- **A Contracts project's catalog (and a web's) holds a public job whose discard is internal:** the discard, internal to
  the platform, is in no client's catalog, and the catalog no longer refuses to be made for it; the platform's still
  refuses a discard that isn't an operation.

### Levee.EntityFrameworkCore
- **Readiness for each role the Host connects as** (the app's context, a separate context, Oxbow's, a drain's): a
  statement run as its login on each probe, its connection judged as an operation's is (verified TLS, its login's
  ceiling). Unhealthy while it doesn't answer, healthy again once it does.
- **A module's tables in the app's one context:** a module of the app's own declares its model in its Adapters,
  `[ModuleModel] internal static void Map(ModelBuilder modelBuilder)`, and each table's isolation on its mapping,
  `e.HasScopeIsolation(c => c.Tenant)`. The project that declares the app's context references the module's Adapters and
  calls the generated `modelBuilder.MapModules()` in its `OnModelCreating`, so the Host's model, the Tool's, `dotnet ef`'s
  and `HoldAggregates<T>()`'s are one. The module's repositories take `DbContext`, which `AddLeveePostgres<T>()` now
  registers as the operation's own `T`. A migration `dotnet ef` writes has the module's tables;
  `migrationBuilder.EnableDeclaredIsolation(TargetModel)` installs each declared table's isolation from that migration's
  own model, and `HoldAggregates<T>()` its holds. A Guid scope is compared as its own text, so only the key
  `Guid.ToString()` spells reads or writes its rows, never another spelling of it (upper case, braces). The Host's start
  holds a declaring table to exactly that policy, and refuses one that casts the scope to a uuid. An OAuth grant kept on a
  Guid-declared table is proven by the schema's own check once `migrationBuilder.UpgradeLeveeSchema()` has run. See
  [Postgres](docs/postgres.md#a-modules-tables).
- **A kept read's fill and a migration never wait on each other forever:** a call sent from inside another's handler or
  check bounds its lock waits at 5s, or the session's own shorter `lock_timeout`. A fill that sends a read of the
  credential table it locked, with a migration queued for that table between them, is answered `store.contention` once
  the read's bound passes, where all three waited forever; returned by the fill, it ends the fill's transaction, the
  migration commits, and the read tried again reads past it. See
  [the decision](docs/decisions/a-fill-and-a-migration-never-wait-on-each-other.md).

### Levee.Oxbow
- **Readiness of the queue, in a process that works it:** Oxbow's worker grants and the worker policy as the jobs role
  holds them, and each queue it works refreshed within 25 minutes (Unhealthy); the queue's leader lapsed past its
  15-second lease (Degraded).

### Levee.AspNetCore
- **`app.MapLeveeHealth(prefix = "/health")`:** `/health/live` answers while the process does, running no check;
  `/health/ready` runs every health check, Levee's and the app's. Each answers its status alone, never cached; it sets
  no authorization, so an orchestrator's Host says `.AllowAnonymous()`.

### Levee.Identity
- **Readiness of sign-in:** its store's tables as the identity role reaches them (Unhealthy); its sweep failed here, and
  not completed since, or ending no turn in 20 minutes (Degraded).
- **The start no longer refuses third-party clients for a missing `[SignedIn(Caller.Delegate)]` record:** it can't see the
  mapping; the build (LEVEE180) holds it.
- **A first sign-in the app provisions:** a supplied scheme answered `ExternalScheme.ProvisionedIn(<partition>)`, and
  `o.SignIn.Provisions(first => new <YourProvision>(first.Partition, first.Subject))`, an internal, idempotent write in that
  partition, sent as the system once Identity holds the account's login, before the cookie. `FirstSignIn` carries the
  partition, the subject, the provider's key and what the provider answered. Done once for that account and login for
  good, under a claim of Levee's kept in the write's own transaction: concurrent callbacks, a retry after a lost answer,
  or the operation changed since make one effect, and what the app revokes later isn't granted again. A write that fails
  is sent again at the next sign-in or by the sweep; a login added on the Logins page or confirmed on an account is
  provisioned too, a guest's once its promotion finished. It runs before `Decides`, so it's judged first: where the app
  declares `EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)`, its trust read must vouch now for the
  address the provider answered at the login's attachment, the scheme still provisioned in that partition; otherwise,
  or on the write's own `Forbidden`, nothing is granted, no one is signed in ("isn't admitted here"), and the login
  waits for its next sign-in.
- **`ProvisionedIn(partition, newWithoutAsking: true)`** skips "new here, or add to an account?" for that scheme: a
  login no account holds makes the account, or keeps the guest's.
- **What the provider answered is kept for a provisioned scheme's first sign-in**, as it is where the app decides, under
  the same 2 KB bound.
- **An address routed to its sign-in method:** `o.SignIn.RoutesAddresses(address => new <YourRouteAddress>(address))`
  names the app's internal read (unscoped or platform, never `[Cached]`) answering the external scheme an address signs
  in by, or null for none. It's asked wherever a code would be issued (the Code page's send, registering, a password's
  second factor) and again where one is redeemed: only none issues or honors a code; a scheme sends the person to its
  provider, so stock Login routes a tenant's address and keeps every declared method for any other; a read that fails,
  or a scheme not offered now, issues none. A routed address counts as no way in when a passkey or login is removed.
  The Host doesn't start with a route beside no code or no external login.
- **A tenant's client secret, sealed and handed only to its provider's token request:** `ExternalScheme { Confidential = true }`
  makes a supplied scheme a confidential client, its secret sealed on the provider's row (keyed by the id the scheme's name carries) in a
  `[Credential]` record beside the issuer it was entered for, where the Composition's
  `services.AddLeveeSchemeSecrets<TRoot, TCredential>(r => r.<YourColumn>, c => c.<YourIssuer>, c => c.<YourSecret>)` says.
  Levee reads it as the code is redeemed, in the scope the scheme's read ran in, and sends it to the token endpoint of that
  issuer's own discovery alone, the app's `ICredentialOpenings` told; a secret entered for another issuer, copied from another
  row or out of the read's scope sends nothing. Refused at start without a supplied source, or with a column the app's store
  doesn't read.
- **A supplied provider is reached as a tenant's endpoint is:** its discovery, keys and tokens over https alone, each
  connection's addresses judged (no private address, the cloud's metadata or this machine), no proxy, cookie or redirect,
  whatever the app configures for every OpenID Connect handler; Levee redeems the code itself, the provider's words on a
  refusal never logged. `o.SignIn.ReachesLocalhost(builder.Environment.IsDevelopment())` reaches a provider on this machine,
  at its own authority alone, refused at start outside Development. The app's events, its `EventsType` too, run inside
  Levee's checks.
- **External logins the app supplies as it runs:** `o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> p) => new ExternalScheme(...))`
  names the app's internal read of one scheme by name, sent as the system wherever sign-in needs that scheme (challenge,
  callback, a login added, the last way in), on any replica and after a restart; the Host makes an OpenID Connect
  `ExternalScheme` (name, display name, issuer, client id) from its answer, called back at `/signin-external/<name>`. A
  third argument names the read of those the Login and Logins pages list; unlisted, one is reached by its name. The start
  counts the source as a scheme offered.
- **A supplied scheme's name is one issuer's for good:** its first login binds it, in `identity.levee_external_schemes`
  (a migration of the Users store), never moved or freed; a name answered by another issuer, or a token naming another,
  signs no one in and counts as no way in.
- **The Login and Logins pages offer the schemes the composition added at start**, never one added to ASP.NET's registry
  later; where a source is declared, adding one as the app runs throws.
- **A tenant's provider vouches as its tenant does:** `o.SignIn.EmailVouchedBy((scheme, login) => ..., (scheme, address) => new <YourTrust>(...))`
  is one trust for every scheme the app supplies. The first reads the address the provider's last answer says; the second
  makes the app's internal read (a read, never `[Cached]`, of no one's scope or in the scope its scheme says), sent as the
  system each time a verified address is read, answering whether that scheme vouches for it now. What it vouches for is
  `Vouched`, matched by invitations and staff grants and nothing else; a scheme with no tenant, a failed read, an address
  outside its tenant's domains or a name no longer resolving to its login's provider vouches for nothing. Declared with
  no source, or with a read sign-in can't send, the Host refuses to start, with the fix.
- **A refusal in a supplied provider's handler events lands on the sign-in's own page:** an app's `context.Fail` (an
  `OnTokenValidated` of every OpenID Connect handler) shows that the sign-in didn't finish, as Levee's own refusals do,
  where it went back to Login.
- **A write at a parent's level reading its caller's addresses** where a supplied scheme's login would be judged is
  refused with the fix (it can't send the read that judges it), never answered without the address.
- **A tenant configures its own confidential provider:** a supplied scheme named `SchemeName.Of(tenant, id)` is read, its
  trust read and its sealed secret opened, in that tenant's partition alone, so the provider's row is the tenant's, in a
  table isolated by it, written by its owner. A scheme read or trust read the app makes for any other scope is refused
  before its handler runs, and so is any read its handler sends to another partition or across every scope; the secret opens only in a table isolated by scope, from the row whose owner is that partition
  byte for byte; a scheme answered `ProvisionedIn` another partition than its name's isn't offered. A name of no partition
  (a row's Guid) is read as before.
- **A tenant-named scheme or trust read holds all it reaches to its partition:** a stream its handler opens, or reads
  (one opened before it too), runs in that partition or in no one's scope, and so does what that stream's admissions send;
  a read its handler sends for a partition of its own narrows the hold, never moves it. A stream's cleanup, run as a held
  read's pull is refused or as it disposes the stream, is held as that read is and as the stream's last pull was (both
  partitions' holds at once leave it no one's scope alone). A read kept across scopes that ends a stream keeps nothing,
  since that cleanup reads for the stream's last reader, not for it. Nothing it sends is answered from a
  `[Cached]` read's kept result, joins a fill in flight, or is kept.
- **A provisioning is judged before its write, whichever path sends it:** the sign-in, a login linked or added, the
  sweep. The scheme must still resolve to its provider, provisioned in the partition its login was recorded in; where
  `EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)` is declared, its trust read must vouch now for the
  address the provider answered at the sign-in that attached the login (kept with the waiting provisioning until it's
  done). Otherwise nothing is written; a write committed before whose acknowledgement was lost is still recorded done,
  even where the write the app makes now reads back, as it's sent, in another partition or in none: the login's claim is
  read in the partition its provisioning was recorded in, and while that can't be read the provisioning waits.
- **A login whose provisioning hasn't committed isn't counted as a way in** when another login or passkey is removed.
- **Readiness holds the identity role to what each declared sign-in feature writes:** `SELECT` on
  `identity.levee_external_schemes` where external logins are declared, `INSERT` there too where a source supplies schemes,
  and `SELECT`, `INSERT` and `UPDATE` on `identity.levee_provisionings` where `o.SignIn.Provisions` is declared.
- **A name the app's source can't make a read of is a scheme not offered:** the factory passed to
  `ExternalLogins(name => ...)` runs where the read's own failure is handled, so one that throws (a name it parses as a
  Guid) sends the challenge back to Login, logged, never a 500.
- **A scheme name that says no partition, made into a read scoped by the partition a name says, is offered nowhere,
  quietly:** anyone may post one (a bare Guid) to ExternalLogin or its callback, so it goes back to Login with no Error
  and no Fix blaming the app's read. A read whose own scope is missing for a name that does say its partition, or a scope
  missing further in, is still the app's to fix, logged as before.
- **The Logins page says when a login doesn't sign you in:** beside it, "waiting to be admitted here" while its
  provisioning hasn't committed, or "not offered here now" when its provider doesn't resolve, as removing another way in
  counts them. Adding a login whose provisioning is refused or doesn't finish, on the Logins page or by confirming it on an
  account, says so instead of going on as if it worked.

### Levee.Web
- **A region refreshed on purpose ([decision](docs/decisions/a-rendered-region-refreshed-on-purpose.md)):** a write's
  answer names the regions it changed, `Http.Response.RefreshRegion(NoteActivity.For(Tenant))`, each refreshed wherever
  the page shows it, a 204's answer and a requester gone included; the page fires `htmx.trigger(element, 'levee:refresh')`
  on a region or inside it, and the nearest region refreshes. A pushed region is left to its stream.
- **A region whose requests overlapped a write into it is read once more** after the last write ends, so a refresh in
  flight as a button posts, or two buttons' answers crossing, leave it as the platform is now.
- **A fragment answers as soon as it hot-reloads:** a web maps its `[Fragment]` components again on each hot reload, the
  way its start does, so one `dotnet watch` adds, or a route or parameter it changes, answers without a restart. A change
  the start would refuse is logged with its `Fix:` and maps nothing; the last mapping that held stays in service. See
  [the decision](docs/decisions/a-new-fragment-mapped-as-it-hot-reloads.md).
- **A fragment route ASP.NET's routing refuses is refused as the web starts:** one it can't parse, or a constraint it
  doesn't know or can't make (`{id:nosuch}`, `{id:min(1,2)}`), or a regex pattern that doesn't parse
  (`{id:regex((a)}`), fails `MapLeveeWeb` naming the fragment, where it was
  mapped and failed every request; on a hot reload it's logged and the last mapping serves on.

### Levee.Http
- **`levee.billed.sends`:** each billed send's end by provider, action, outcome and whether the vendor may have received
  it, never its connection or origin.

### Levee.Cli
- **`levee new`'s Host maps `app.MapLeveeHealth().AllowAnonymous()`** in every shape, Levee.AspNetCore referenced by an
  MCP-only Host too.
- **`levee new`'s access policy accepts what a module grants:** `_ when request.ModuleGranted => null`, below its owner arm.
- **`dotnet levee new`'s context calls `modelBuilder.MapModules()`:** a first module's reference takes no edit to it.
- **`dotnet levee brief [HOST] [--no-build]`, run in an app, lists the app's own shapes beside Levee's:** each `[Brief]`
  in the projects and packages its Hosts build with (a module's operations, its Host part), under the same needs,
  marked with its project. It builds each Host first; a Host that doesn't build is named above the index with its fix
  ([Quickstart](docs/quickstart.md#the-brief)). The scaffold's `AGENTS.md` says where an app's entry points.
- **`generate web` registers the web's client with `LeveeWebCatalog.Catalog`,** so a module's Contracts the web
  references is sent through it too.

### Levee.Analyzers
- **A module's grant is held as a policy is:** it reads the scope's key in `GrantsAsync` or what it calls (LEVEE113), and
  holds nothing that acts (LEVEE117). A policy's branch that grants only what a module granted (`request.ModuleGranted`) is
  credited by LEVEE113.
- **A module's Host part, `<LeveeRole>HostPart</LeveeRole>`:** its pages, callbacks, endpoints and middleware, on ASP.NET
  Core, seeing Kernel and Contracts alone. A Host alone references it: a Composition, a Tool, a Projection or a web
  referencing it fails the build (LEVEE002), as does one referencing anything but Kernel and Contracts, or Levee.Http.
  It makes no principal, holds none, and binds none from a request as an endpoint's, a controller action's or a Razor
  Page handler's parameter (its own or one it inherits), alone or in a collection (a class deriving from `List<T>` too):
  its mapping takes the caller as a delegate the Host supplies, as `MapLeveeOperations` does (LEVEE021), and that
  delegate, and a sign-in its setup declares, are judged at the Host by what they can return (LEVEE178, LEVEE180).
- **LEVEE196:** a Host that references a Host part calls one of its mappings, a public `Map…` extension on
  `IEndpointRouteBuilder` (or `IApplicationBuilder`); registering its services or calling another of its helpers isn't
  mapping it.
- **LEVEE197:** a grant or start check its project's registration can't name (private to its type, file-local, generic)
  or compose (a struct) is refused, rather than never asked.
- **LEVEE198:** a Host referencing a Host part composes the module it sends: every public operation of each Contracts
  project the part sends is served where the Host composes.
- **A module is composed by one reference:** each project's generated registration now registers an Application's
  `IAccessGrants` and an Application's or Adapter's `IStartCheck`s, as it does its handlers and adapters, once however
  many roots run it. A grant or check there is registered by nothing else.
- **`MapModules()` is generated in every project declaring the app's context**, none before its first module, so the
  context calls it from the start.
- **LEVEE185:** a `[ModuleModel]` is an internal static method of an Adapter project taking the one `ModelBuilder`.
- **LEVEE186:** a module's model is mapped by the app's context: each context of the project that references the
  module calls `MapModules()` on its `OnModelCreating`'s `ModelBuilder`, the context `AddLeveePostgres<T>()` makes the
  unit of work maps every module its project sees, and a composition root refuses a module no context it composes maps.
- **LEVEE002** admits an Adapter's reference to a module's Adapters (one that declares a model), and refuses the app's
  code naming anything of them.
- **LEVEE178 judged by what a mapping can return:** a delegate returning only what no guest's could be is judged as the
  generated mapping where it's installed or reaches it; a user-defined conversion, a cast or pattern to a guest's record,
  or a mapping handed on from a Composition or fixture is left alone; a Composition's or TestSupport's member that
  declares guests is published, and the Host calling it is judged.
- **LEVEE180: third-party clients act as a record the app marks**, judged as LEVEE178 judges guests.
- **A web's client sends a module's operations beside the app's:** a Web project that runs is generated
  `LeveeWebCatalog.Catalog` (`Levee.Generated`), the public operations of every Contracts project it references,
  composed from the catalog each publishes; an operation two of them name fails the web's build (LEVEE103). A client
  given one Contracts project's catalog where the web references several is refused (LEVEE188), and LEVEE002, LEVEE008
  and LEVEE012 tell a web to register `LeveeWebCatalog.Catalog`, a shared Web project the catalog its web passes. See
  [Webs](docs/web.md#a-modules-operations).
- **LEVEE021 refuses a collection of principals held where a principal isn't:** a field, property or constructor
  parameter of a class deriving from a collection of one (`class Callers : List<SystemPrincipal>`) in Kernel, Contracts,
  Domain, Application, an Adapter, a Projection or a Host part, as it refused a `List<SystemPrincipal>` or an array; and
  a factory of them however deep (`Func<Factory>` where `Factory` returns `Func<SystemPrincipal[]>`), read from each
  delegate's and collection's definition, so one that hands back itself, or a larger instance of itself, still ends.

### Docs
- **[Deploying](docs/deploying.md#a-hosts-health):** a Host's health: what liveness and readiness ask, Unhealthy and
  Degraded, the orchestrator's probes, and keeping them off the public address.
- **[Telemetry](docs/telemetry.md#what-an-operator-watches):** what an operator watches, beside a Host's readiness: each
  measure, its tags and what it says, Oxbow's queue metrics for jobs waiting.
- **[A module](docs/modules.md):** a part of the app built apart, its projects composed by one reference, its Host part
  mapped by the Host, linking each of its parts' pages.
- **[Deploying](docs/deploying.md#a-start-check-of-the-apps-own):** a start check of the app's own.
- **[Postgres](docs/postgres.md#a-modules-tables):** a module's tables, from its mapping to the migration; the docs'
  example app composes a module of its own (Onboarding) and scaffolds its migration with `dotnet ef`.
- **[Web](docs/web.md#a-region-refreshed-on-purpose):** a region refreshed on purpose, from a write's answer and from the page.
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions).**
- **[An address routed to its provider](docs/sign-in.md#an-address-routed-to-its-provider):** the read, what each answer
  does, and why it routes by a verified domain.
- **[Its client secret](docs/sign-in.md#its-client-secret):** where a confidential scheme's secret is sealed and when it's
  sent; [security](docs/security.md#footholds): what a tenant's say over its provider can and can't reach.
- **[External logins the app supplies](docs/sign-in.md#external-logins-the-app-supplies):** the read, its answer, listing,
  and what holds a name to its issuer.
- **[An invitation's first sign-in](docs/sign-in.md#an-invitations-first-sign-in):** a tenant's provider vouching for its
  tenant's domains, and refusing an out-of-domain answer as the app's admission.
- **[A tenant's own provider](docs/sign-in.md#its-client-secret):** the example's `sign_on.configure` refuses, before
  anything's kept, an issuer sign-in can't reach (not https, user info, a query or fragment) and a blank client id or
  entered secret (`sign_on.client_invalid`), since the issuer is the row's for good.
- **[A module's tables](docs/postgres.md#a-modules-tables):** the module's mapping keys its rows by the id the module
  assigns (`ValueGeneratedNever()`), which a row keeping a sealed credential needs to migrate.
- **[Its client secret](docs/sign-in.md#its-client-secret):** the provider's mapping keys it the same way.
- **[From the scaffold](docs/sign-in.md#from-the-scaffold), [A module](docs/modules.md#its-parts):** what the app keeps for
  sign-in, or a module's tables, needs the migration setup the scaffold doesn't make: `dotnet ef`, the design-time
  factory and a first migration with `AddLeveeSchema()`.
- **[The dev loop](docs/web.md#the-dev-loop):** an app that exits after it was up waits on its watch for the next save.
- **[Webs](docs/web.md#a-modules-operations):** a module's operations sent through the web's one client, and the shared
  Web project's registration taking the catalog from each web; LEVEE188 in [the rules](docs/rules.md).
- **[Postgres](docs/postgres.md#per-operation):** a sent call's lock waits, bounded, and why.
- **[Roadmap](docs/roadmap.md):** 0.14.0 takes a module of the app's own: what an app's part needs to compose as one
  (its policy grants, tables, start checks, brief entries and entry point), each contract opened against a real module.
- **[Roadmap](docs/roadmap.md):** 0.14.0's module of the app's own takes what a trial building one found: a web sending
  a module's operations and a module's Host part, beside its tables, grants, checks and brief. Sign-in's seams a module
  builds on are open decisions: external schemes an app supplies as it runs and whom each vouches for, an address
  routed to its sign-in method, and a first sign-in by a login the app provisions.
- **[Sign-in](docs/sign-in.md):** "From the scaffold" says the Tool registers a web once it knows the web's URL.
- **[Roadmap](docs/roadmap.md):** 0.14.0 takes a Host's health and what it measures, and what 0.13's releases left open: LEVEE178 judged by what a mapping can
  return, a Host's delegate record judged at build, a kept read's fill and a migration that never wait on each other, and
  a rendered region refreshed on purpose. Each is an open decision.
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions):** the judgment before the
  write; the example's write no longer checks the domain itself.
- **[An address routed to its provider](docs/sign-in.md#an-address-routed-to-its-provider):** one tenant verifies a
  domain, held by a unique index over verified claims across every tenant's rows; the verification written through
  `IFlush` answers its declared `sign_on.domain_taken`. The example's domains are claimed, verified and read from that
  table; two first claims of a domain in one tenant at once are taken in turn, the second answered the first's proof or
  `sign_on.domain_claimed`, never the unique key's `conflict`.
- **[Its client secret](docs/sign-in.md#its-client-secret):** the tenant's first owner is its founder (`Join.Found`).
- **[A first sign-in the app provisions](docs/sign-in.md#a-first-sign-in-the-app-provisions):** what the person sees
  while a login's provisioning waits.

### Repository
- **An installation of 0.13.1 is upgraded from in the tests:** its schema, grants and drain as its own CLI prints them.

## 0.13.1 (2026-12-11)

What 0.13.0's two trials and its workers found, answered. Moving the scaffold to Levee.Identity is steps that each build and pass their tests, its MCP line compiles, and a sign-in code in development is shown by a compiled outbox of the app's own; a Host refused as it starts does no work and logs nothing beside its refusal, now that sign-in's sweep and Oxbow 1.0.1's queues wait for it to have started. Guests declared with no record to sign in as, or one that lost its mark, are refused in the build; an email field takes any mailbox; the owner's transaction is spared its TLS check only by the source that made it, and a pinned read under a fill kept across scopes proves its credential under a held lock. A region's first paint can be its fragment, rendered with the page (`HxRegion Rendered`), so it isn't fetched again on load.

**Upgrading:**

- **A Host or test that declares guests (`o.SignIn.Guests`) and maps tokens by the generated `LeveeSignIn.Principal` marks
  its guest's record, refused otherwise (LEVEE178):** add `[SignedIn(Caller.Guest)]` to its `IGuestPrincipal`, or declare
  one marked so, beside its other `[SignedIn]` records. Its guests' calls were answered 401 before.
- **An app that pins Oxbow's packages itself moves them to 1.0.1:** `Oxbow`, `Oxbow.EntityFrameworkCore` and
  `Oxbow.DataProtection`, the version `Levee.Oxbow` and `Levee.Testing` now take.
- **A test that starts a Host's hosted services by hand, not through the Host, says the Host has started for its jobs to
  run and sign-in's sweep to begin:** Oxbow 1.0.1 works its queues, and sign-in's sweep starts, once
  `IHostApplicationLifetime.ApplicationStarted` fires, which only the Host's own start does. Start the Host, or call
  `NotifyStarted()` on its lifetime (`Microsoft.Extensions.Hosting.Internal.ApplicationLifetime`) once the services have
  started.
- **A region adopting `Rendered="true"` loses its content, refused otherwise (LEVEE179):** remove the placeholder or the
  child component between its tags, `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />`. A region keeping its placeholder omits
  `Rendered`.

### Levee.EntityFrameworkCore
- **A member's or a parent's read sent under a read kept across scopes proves a credential the platform's only under a
  lock taken before its snapshot:** its repeatable-read snapshot predates its own lock on the credential's table, so its
  proof counts where the fill (or a read between) holds that table on the same database and connection settings; on
  another database (a connection chosen per call) the platform's credential is refused before it opens, where a policy
  changed in between could have been read as it was. See
  [the decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md).
- **The owner's transaction across scopes is judged by the data source that opened it:** `LeveeOwner.AcrossScopesAsync`
  exempts an unverified connection only where `LeveeDataSource.Create` made its data source and let it connect unverified
  (in Development, or `VerifiedElsewhere`). A connection opened by hand with the same settings as such a source, or from
  one made unverified outside Development with no reason, is refused, where its settings alone had exempted it.

### Levee.Oxbow
- **Oxbow 1.0.1: a Host refused as it starts begins no job:** `Levee.Oxbow` and `Levee.Testing` depend on Oxbow 1.0.1,
  where they depended on 1.0.0. Oxbow checks its schema as the Host starts and works its queues once it has started, so
  a check that refuses once the Host listens leaves a due job (Levee's `levee_process_keys` and `levee_job_ends` among
  them) untaken, and nothing is logged beside the refusal as the database's failure
  ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md)).

### Levee.Identity
- **A mailbox not in ASCII (`ασ@example.test`) can be sent a code:** the sign-in and account pages' email fields are text
  with the email keyboard and autofill (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser
  refuse the address before the server, which takes it, saw it.
- **A Host refused as it starts never sweeps:** sign-in's sweep waits for the Host to have started, so a check that refuses once it listens is no longer logged beside a database connection's failure from a sweep meeting the Host being disposed ([the decision](docs/decisions/a-refused-start-logging-the-databases-failure.md)).

### Levee.Web
- **[A region whose first paint is its fragment, rendered with the page](docs/web.md#what-a-region-shows-first):**
  `<HxRegion Get="@NoteList.For(Tenant)" Rendered="true" />` renders `Get`'s component itself, with the values its `For`
  was given, inside the page's request and as its caller, and never fetches it as it's shown: no `load` trigger, and on a
  plain region no `hx-get` (an `HxButton` inside still morphs it). With `Push` or `Live` it's that live region's first
  paint, the fragment no longer written twice. Given content too, it refuses to render. Regions written as before are
  unchanged. See [the decision](docs/decisions/a-region-rendered-with-its-page.md).

### Levee.Http
- **The refusal says why:** a credential refused that way is named as the platform's, read where nothing held its table,
  with what to read it through instead.

### Levee.Cli
- **`dotnet levee generate form` writes an email field (`Format = "email"`) as text with the email keyboard and
  autofill** (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser refuse a mailbox not in
  ASCII before the app saw it, so a form takes the same mailboxes sign-in does. A form already generated keeps its field.
- **`dotnet levee generate live` writes its page's region rendered with the page:** `<HxRegion ... Push="..." Rendered="true" />`,
  in place of the list component written again as its content.

### Levee.Analyzers
- **[LEVEE178](docs/rules.md#levee178-guests-sign-in-as-a-record-the-app-marks): guests declared where the app's records
  mark none for them are refused at build.** A Host (or a test composing one) calling `o.SignIn.Guests(...)` whose
  `[SignedIn]` records, its own or its Composition's, hold no `[SignedIn(Caller.Guest)]` built and started, and every call
  a guest made was 401. So is one whose guest's record (an `IGuestPrincipal`) is unmarked, named in the message, while
  every mapping the Host writes is the generated `LeveeSignIn.Principal`. Only an app already broken that way is refused:
  one that makes its guests' principal itself, maps by a mapping of its own, or marks no record at all, isn't judged. See
  [the decision](docs/decisions/guests-declared-with-no-record-to-sign-in-as.md).
- **[LEVEE179](docs/rules.md#levee179-a-rendered-region-is-its-fragment-alone): a rendered region given content is
  refused at build.** `<HxRegion ... Rendered="true">` with content between its tags, which it would never show.

### Docs
- **A held socket's billed send is fenced by its claim alone, and why that's enough:** the decision on a billed send from
  a long step says why no fence on the job's attempt is needed beside it (the claim is held and checked in the send's own
  record transaction), and a test holds a lapsed and a replaced claim to recording and sending nothing.
- **[Antiforgery](docs/web.md#antiforgery):** a refused request is answered by its kind: htmx gets the problem, `antiforgery.invalid`; a plain form's post the 400 alone, its body the app's status page's.
- **[Third-party clients](docs/clients.md#third-party-clients) in Clients, catalog & MCP:** a client's metadata document,
  dynamic registration and the marked resource, pointing to Sign-in where they're whole.
- **[Sign-in in development](docs/sign-in.md#in-development): a sign-in code read from a development outbox:** the mail port chosen by `Providers:Mail`, the vendor's adapter in production and an outbox adapter in Development, its directory a settings record and its time the `TimeProvider`'s, each send written once and whole before it's there, its file its owner's alone.
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold): each step builds and its tests pass:** what sign-in sends (its operations, handlers, mail port and the policy's grant to `levee.identity`) comes with the tests LEVEE127 asks for, before the Host names it, and the tests' store and the Host's identity login come before the Host reads them; the web step says what its tests take.
- **The guides name the namespace a snippet's types come from where the scaffold doesn't import it:** `using
  Levee.Identity;` for `AddLeveeIdentity` and `LeveeIdentitySetup` (the Host, the Tool, the test fixture) and `using
  Levee.EntityFrameworkCore;` for a migration's `AddLeveeSchema`.
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold), the Host:** its MCP takes `request.User is { } user ? LeveeSignIn.Principal(user) : null`, where the step's unguarded call didn't compile on a nullable user.
- **[`LeveeSignIn.SignOut`](docs/web.md#signing-in) and antiforgery:** the result checks no token itself, but the web
  checks the page's on the app's endpoint as on any post, so a form posting to it carries one; a GET that signs out
  whoever asks is still logout CSRF.
- **[Clients](docs/sign-in.md#clients) and [in development](docs/postgres.md#in-development):** the Tool's development settings are `src/<App>.Tool/appsettings.Development.json`, not another app's path.

### Repository
- **An installation of 0.13.0 is upgraded from in the tests:** its schema, grants and drain as its own CLI prints them.
