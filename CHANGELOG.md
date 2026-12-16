# Changelog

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
