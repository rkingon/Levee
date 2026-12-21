# Changelog

## 0.20.1 (2026-12-20)

Oxbow 1.2.1: a job's cancel, or a queue's pause or resume, acts only on what its row says, so a role with no grants on
the queue (the app's runtime role) can't cancel or pause by a notification alone once every Host runs 0.20.1. A web's own
sign-in page runs every step of a sign-in, at it or beneath it, in the moments after a session ended
(`o.Paths.SignInAgain`), and a web can sign in only on that page (`o.Paths.SignIn = null`). And 0.20's doc corrections.
No migration and no schema change: a 0.20.0 Host runs beside 0.20.1 on the upgraded database; the order to roll it is
[From 0.20.0 to 0.20.1](docs/deploying.md#from-0200-to-0201).

**Upgrading:**

- **`LeveeWebPaths.SignIn` is `string?`:** null is a web that signs in only on its own page. Code that reads
  `o.Paths.SignIn` and passes it where a `string` is expected sees a nullable warning (an error under warnings as errors):
  read it as `o.Paths.SignIn ?? o.Paths.SignInAgain ?? throw new InvalidOperationException("No sign-in path.")`
  (`MapLeveeSignIn` refuses to start with neither), or keep the path the app set. A web that leaves it set keeps the
  provider's sign-in mapped; no schema changes, and a 0.20.0 Host runs on the database a 0.20.1 Tool upgraded.
- **The paths beneath the app's own sign-in page answer a session that just ended as no one:** a web naming
  `o.Paths.SignInAgain` whose own endpoints beneath that page relied on the ended moment answering as ended (an endpoint
  that isn't a sign-in step) moves them elsewhere.
- **Oxbow 1.2.1:** an app that pins `Oxbow`, `Oxbow.EntityFrameworkCore` or `Oxbow.DataProtection` pins 1.2.1, which
  `Levee.Oxbow`, `Levee.Inbound` and `Levee.Testing` take. Neither Oxbow's schema nor Levee's changes: no migration, and
  a 0.20.0 Host runs beside 0.20.1 on one database. A role that can't write the job's or queue's row (the app's runtime
  role) can't cancel a job, or pause or resume a queue, by a control message alone once every Host that works the queue
  runs 0.20.1; a 0.20.0 Host still acts on the message alone.

### Levee.Cli
- **`generate adapter`'s stand-in indents its members as the rest of the file does** (four spaces, no longer eight).

### Levee.Oxbow
- **A cancel, pause or resume notification acts only on what its row says (Oxbow 1.2.1):** Postgres checks no privilege
  on `NOTIFY`, so through 0.20.0 code running as the app's role, past what the build sees, could cancel a running job or
  pause or resume a queue with one. A node now reads the job's `cancel_attempted_at` or the queue's `paused_at` and acts
  on that; `IJobs.CancelAsync` and staff's cancel behave as before
  ([the decision](docs/decisions/oxbow-control-messages-held-to-the-queue.md)).

### Levee.Web
- **The app's own sign-in page lays its steps out beneath it:** for the thirty seconds a session's cookie is read as
  ended, the page named `o.Paths.SignInAgain` and every path beneath it, any method, answer it as no one (`/log-in/verify`;
  `/log-in-x` is another page, still answered as ended; a path of Levee's own beneath it keeps its own answer), and a
  fragment or live region of a step refused as no one leaves the browser where it is ([Webs](docs/web.md#in-production)).
- **A web signs in only on its own page:** `o.Paths.SignIn = null` beside `o.Paths.SignInAgain` maps no provider
  sign-in, and everywhere Levee would send a browser to it goes to the page instead; a guest's work a sign-in is still to
  move is moved by the page's first-party sign-in, also while the guest's session waits on that move. Sign-out, the guest
  start and the same-site step stay mapped. `MapLeveeSignIn` refuses to start with neither named
  ([the decision](docs/decisions/a-web-signs-in-only-on-its-own-page.md)).
- **A web with no provider sign-in runs its page's steps as no one, a session past its access token, only while the
  provider leaves the refresh it was asked unanswered and a guest's move is still to be answered:** a session store that
  can't be asked, a refresh never sent, or another replica's refresh still to be published answers the page's posts and
  steps 503 as everywhere else ([Webs](docs/web.md#in-production)).
- **A boosted navigation to a page whose HTML opens with a comment is a whole document:** the runtime takes the app's
  sign-in page's naming from its head as from any page's, so leaving a step for it drops the step's naming.

### Levee.Analyzers
- **LEVEE022's message on Oxbow's channels** says what a notification of the app's still does (prompts Oxbow's workers
  to read another tenant's jobs or queue), no longer that a control message cancels, pauses or resumes them.

### Docs
- **From 0.19 to 0.20:** the Levee020 migration's file adds `using Levee.EntityFrameworkCore;`, which `dotnet ef` doesn't
  write ([deploying](docs/deploying.md#from-019-to-020)).
- **Quickstart:** the CLI installed in a tool manifest, beside `dnx`, and `--sign-in` in the flag table
  ([Quickstart](docs/quickstart.md)).
- **A web's client under `dotnet levee dev` on the app's own database:** the Tool run by hand with the web's URL dev lists,
  since `dev tool` runs against dev's database alone ([Clients](docs/sign-in.md#clients)).
- **An MCP listing refused:** any refusal under 500, `429 quota.exceeded` included, keeps its status as its JSON-RPC code,
  and a problem whose `kind` isn't Levee's reads as `platform.unreachable` ([MCP](docs/clients.md#mcp)).
- **`pwd+otp`** is the method the app's sign-in decision is asked with (`SignInAttempt.Method`), not an `amr` claim on the
  token ([sign-in](docs/sign-in.md#an-authenticator-app-as-the-second-factor)).

## 0.20.0 (2026-12-19)

Seams that unblock the app, each the smallest one Levee owes it: the app's own sign-in page for a browser whose session
ended (`o.Paths.SignInAgain`); a third-party client acting at one of a partition's sub-scopes (`t.Subscopes`); an
authenticator app as a password's second factor (`SecondFactorBy`); an organization wound down in one platform write
(`IMemberships.EndParentAsync`); a vendor's document read as its bytes (`reply.Bytes`); the app's own flag service behind
`[Gated]` (`IFlagSource`); a remote MCP server listing each caller only what it may call (`LeveeMcpOptions.List`, now
required beside `Send`); and `dotnet levee new --sign-in`, sign-in's wiring written the same in every app. The decision
record made honest: each decision a later one supersedes names its successor. A 0.19.1 Host runs beside 0.20 on the
upgraded database; the order to roll it is [From 0.19 to 0.20](docs/deploying.md#from-019-to-020).

**Upgrading:**

- **An in-process MCP server's `tools/list` asks `Principal` who's listing whenever it lists a tool of Levee's:** where neither the access policy
  nor an admission answers listing and no operation is listed to staff alone, it used to list every tool asking no one. A `Principal` that throws for a
  `tools/list` request (no tool's parameters) now fails the listing with `caller.unconfirmed`, as a call does; one that
  maps a presented credential or a signed-in user to no one lists none. There, a request that presented nothing and maps
  no one is still listed every tool; elsewhere it's listed none, as before.
- **The count of wrong tries is ended by each serving Host as it runs:** until every replica runs 0.20, a code-only
  sign-in or a first-party grant answered by a 0.19 replica ends the count before the app's checks, as 0.19 did. No
  schema change.
- **An MCP server that sends over the wire (`LeveeMcpOptions.Send`) sets `List` too, or it refuses to start:**
  `o.List = (request, ct) => ...` sends `GET /ops` over the same wire as `Send` does, as the same caller, and hands back
  its answer as it came (an error as the `Result`'s error). Its `tools/list` then shows each caller what the platform
  lists them ([MCP options](docs/clients.md#options)). Upgrade the Host first where it serves a `[Gated]` operation, one
  whose `[OperationMetadata]` holds a type, one with a metadata attribute put on twice, or one with two whose names differ
  only by namespace or the `Attribute` suffix: a 0.19 Host's `GET /ops` fails listing one, so the server's `tools/list`
  answers that error until it runs 0.20.
- **An action's own `Accept` is the only one sent:** a request that sets `WithHeader("Accept", ...)` no longer also asks
  for `application/json` (or `text/event-stream` for a streamed send). An action that relied on both names both:
  `WithHeader("Accept", "application/vnd.acme+json, application/json")`.
- **A client consented at a sub-scope:** nothing to run; `t.Subscopes(...)` is the app's choice. During a rollout a 0.19.1
  replica answers and refreshes a consent a 0.20 replica offered at `acme:live`; a request started on a 0.19.1 replica
  offers the partitions alone.
- **Nothing to do unless the app answers flags with its own service:** an app on `Levee.Plans` gates and lists as it did.
  To answer flags with the app's own flag service, register its `IFlagSource` in every process that dispatches, and only
  once every replica runs 0.20 (a 0.19 replica reads `Levee.Plans` alone). While it rolls out, by version or by
  configuration, have it answer null (or what `Levee.Plans` answers) for each flag moving to it, until every process has
  it ([A flag from the app's own flag service](docs/plans.md#a-flag-from-the-apps-own-flag-service)).
- **Levee.Invitations' and API access' schemas are at version 4, and Levee's has `levee_parent_end`:** add a migration
  (`dotnet ef migrations add Levee020`) whose `Up` is `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")`
  where Levee is in a schema of the app's), then run the 0.20 Tool, its migrations, modules and grants, before rolling 0.20
  Hosts, which refuse to start on a module of an earlier version; without the migration the modules install and
  `EndParentAsync` is refused until it runs. A 0.19 Host runs beside it unchanged. To roll back, roll back the Hosts only:
  don't rerun the 0.19.1 Tool on the upgraded database, which refuses modules a newer release recorded. An app's own
  `IMemberships` compiles as it is, and refuses `EndParentAsync` with the fix until it implements it
  ([From 0.19 to 0.20](docs/deploying.md#from-019-to-020)).
- **An app's `AGENTS.md` from an earlier `dotnet levee new`** still names the version it was scaffolded at, and copies text
  of that version's brief: nothing reads it as Levee's, but an agent may. Delete the version and the two copied paragraphs,
  or leave the file as it is; `dotnet levee brief` is always the pinned version's.
- **An authenticator app as a password's second factor:** declare `SecondFactorBy(...)` only once every replica runs 0.20.
  A 0.19 Host can't check an authenticator's code: a flow it's handed answers as a code that didn't sign in, and its own
  password sign-in follows what its own build declares.
- **A Host refuses to start on a sign-in store its Tool hasn't migrated:** run the 0.20 Tool's
  `LeveeIdentitySetup.MigrateAsync` and grants before the Hosts, as every deploy does (0.20 adds no migration of its own).
  A Host whose identity login can't reach the database refuses to start too, saying so.
- **A pipeline test's fixture for a Host on Levee.Identity sets up sign-in's store:** the `identity` role,
  `LeveeIdentitySetup.MigrateAsync`, its grants and the Host's `Postgres:Logins:identity`, as
  [the fixture](docs/testing.md#you-write) does, before the Host is built. A fixture written before 0.20 that
  skips these now fails the Host's start, as a deploy would.
- **Codes from a 0.19.0 Host during the rollout:** a 0.19.1 or 0.20 Host stamps a code after the address's last one, a
  0.19.0 Host its own clock's time. Beside a 0.19.0 Host whose clock runs behind, the code it sends after a newer Host's is
  not the live one (the earlier is, on every Host), and one at the very same stamp leaves both live, until the last 0.19.0
  Host stops; roll through 0.19.1, or keep the replicas' clocks together.
- **`CodesPerClientPerHour` counts a client address's requests:** each request for a code counts, whatever came of it,
  where it counted the codes sent, so a visitor asking for addresses past their own hour's codes reaches it sooner. A 0.19
  Host's requests aren't among them during the rollout.
- **An MCP client that reads a refused `tools/list` by its JSON-RPC code:** a caller's refusal is now coded as its HTTP
  status (`401` unauthenticated, `403` access not granted, `429` too many), no longer `-32603`; a server's failure
  (`caller.unconfirmed`) stays `-32603`. The message is Levee's problem body, as before.
- **A right password no longer ends the count of wrong tries before its code:** where a code follows the password
  (`Passwords(secondFactor: true)`), the wrong passwords and codes before it count towards lockout until the code is
  proved. Until every replica runs 0.20, what a step answered by a 0.19 replica checks is 0.19's: its password step ends
  the count, and a code it redeems is checked against the account as the page found it, not bound to the account as the
  password proved it, and its wrong guess counted only if the browser waits.

### Levee
- **`Consent.Scope`** is the key a consent acts at: a partition, or one of its sub-scopes where the app offers them.
- **`IFlagSource`: a flag answered by the app's own flag service** (Microsoft.FeatureManagement, OpenFeature, its own):
  asked a `[Flag]`'s name and the partition, it answers on, off, or null to leave the flag to `Levee.Plans` (off without
  it). `[Gated]` admits, refuses `flag.off` and lists by it, and it alone satisfies the start's check of a gate, so an app
  with no plans gates with no `Levee.Plans`; a `[PlanLimit]` still needs `Levee.Plans`. Asked as a check is; one that
  throws fails the call or the listing, never opens the gate
  ([the decision](docs/decisions/a-flag-answered-by-the-apps-own-flag-service.md)).
- **`IFlags.IsOnAsync<TFlag>`:** a handler's read of a flag for its partition, the gate's answer, with or without
  `Levee.Plans`; `IPlans.IsOnAsync` gives the same answer.
- **A gate nothing answers refuses the Host's start** as it starts, not only when the dispatcher is first made.
- **`Error.FromResponseAsync(response, ct)`: a sender of the app's own reads the platform's failure back as its error.**
  A remote MCP server's `Send` and `List` (or any sender over the app's own `HttpClient`) had only `Error.Of`, which
  refuses `internal`, so a Host's bug reached the agent as another kind, or a throw, its trace lost. It's the reader
  `Levee.Client` uses: a problem agreeing with its status is the platform's kind, code, fields and trace, `internal`
  included; a 401 or 403 with no body (the Host's authentication refusing an expired key before any operation reads it)
  is `unauthenticated` or `access.not_granted`, the caller's to fix, never something to try again; anything else (a
  proxy's page, a body that breaks off, one past 1 MiB, the most taken to parse) is `platform.unreachable`; each keeps
  `Retry-After` ([MCP options](docs/clients.md#options)). A read broken off as the caller's token is cancelled throws
  that cancellation.
- **`IMemberships.EndParentAsync(organization)`:** from a platform write naming an organization, every member removed, the
  last owner included, every client registered at it revoked and every pending invitation to it ended, at once; the app
  retires its own rows of it in the same handler. Refused, nothing changed, while a project under it would be left with no
  owner, or a credential receipt for a client at it is open. While its write commits it holds every project's membership
  change, every project's move, every credential receipt, every client issued and, where the app issues clients, every one
  the platform revokes still, and the organization's own clients, a token issued to one included, not by itself a token to
  another organization's client: keep what follows it in the write short
  ([An organization ended](docs/security.md#an-organization-ended),
  [the decision](docs/decisions/an-organization-wound-down.md)).
- **`scope.parent_held`:** an organization's ending refused while a project relies on its owner or a receipt to it is open.
- **`IdentitySender.Subject`** (`levee.identity`): the subject Levee.Identity sends the app's operations as, beside
  `InvitationSender.Subject` and `WebhookSender.Subject`, so the access policy grants sign-in's operations to
  `SystemPrincipal { Subject: IdentitySender.Subject }` and a typo no longer compiles
  ([the decision](docs/decisions/levee-identitys-own-subject-named.md)).
- **An app built through a symlinked path** (macOS's `/tmp`) has its `.editorconfig` applied as through its real path:
  Levee's build hands the compiler each `.editorconfig` by its real path too, as the compiler names the sources, so a
  `dotnet ef` migration is generated code there too ([the decision](docs/decisions/the-scaffolds-migrations-glob-through-a-symlink.md)).
- **A flag the app neither sources nor plans** names `services.AddSingleton<IFlagSource, YourFlagSource>()` in its `Fix:`,
  as plans.md registers one.

### Levee.AspNetCore
- **`GET /ops` lists a `[Gated]` operation:** it failed for any caller listed one, since the gate's flag is a type, which
  its metadata couldn't write. A type in an operation's metadata is written as its full name
  (`"metadata": {"Gated": {"flag": "Acme.Contracts.BetaReports"}}`).
- **`GET /ops` lists an operation whose metadata repeats or shares a name:** an `AllowMultiple` metadata attribute put on
  twice, or two whose names differ only by namespace (or by the `Attribute` suffix), failed the whole listing. Each is
  now an object under a key of its own: its short name as before where no other on the operation shares it, else its
  full name; one put on more than once is `Name#1`, `Name#2`, in the order it's declared. Every listing that answered
  before answers the same.

### Levee.Cli
- **`dotnet levee new --sign-in`** writes sign-in's wiring on Levee.Identity, the same in every app: the module and the
  Host side referenced, the Host signing people in by an emailed code, the policy's grant to `IdentitySender.Subject` and
  its tests, the pipeline fixture's store, the Tool's store and its webs' clients (`Identity:Webs:<Web>`), and each web
  signing in through the Host with its Development client. The code's delivery and who signs into which web are stubs that
  refuse until the app writes them. It implies `--tool`; the wizard asks it
  ([the decision](docs/decisions/levee-new-with-sign-in.md)).
- **`dotnet levee generate web`** in an app whose Tool registers its webs from `Identity:Webs` (as `new --sign-in` writes
  it) adds the web's Development client there and in the web's own settings.
- **`dotnet levee new` writes nothing version-bound into `AGENTS.md`:** no version and none of the brief's own text; it
  sends an agent to `dotnet levee brief`, which the pinned tool prints
  ([the decision](docs/decisions/an-upgraded-apps-agents-md.md)).
- **`levee new --sign-in`'s decision stub logs why no one signs in**, a Warning with its `Fix:`, and still refuses; the
  delivery stub's `Fix:` says to drop `sign_in.delivery_unwired` from the operation's `Errors` and its test once it sends.
- **`dotnet levee docs` says what superseded a decision:** a decision a later one supersedes reads `superseded by`
  (or `partly superseded by`) its successor, on the decision itself and in `decisions` and `decisions/why-not`, so an
  agent reading an old hold no longer takes its advice as current. `decisions/levee-package-prefix-reservation.md`
  says where it moved.

### Levee.Client
- **A 401 or 403 with no body is `unauthenticated` or `access.not_granted`,** where it was `platform.unreachable`, and a
  failure's body past 1 MiB is `platform.unreachable`, held no further: the client reads a failure as
  `Error.FromResponseAsync` does. So a web's htmx region whose platform refuses no one by its status alone (an `/ops`
  marked `.LeveeResource(...)`) goes to sign in, the app's `SignInAgain` page where it names one, and back, where it showed
  the platform unavailable.

### Levee.EntityFrameworkCore
- **The start check of a write held to a root it may only read** names the policy in a fixed order, so EF no longer warns
  of a `FirstOrDefault` without `OrderBy`.

### Levee.Http
- **A document read as its bytes:** an action's read takes a body that's no record (a PDF, an image, a tenant's export)
  with `reply.Bytes(expectedMediaType)`, held to that media type (another, or none, is `provider.unexpected_response`)
  and read within `MaxAnswerBytes`. Only an `Acts.Reads` action sent whole reads bytes; any other is answered
  `provider.unexpected_response` with its fix ([Vendor calls](docs/providers.md#a-document-read-as-its-bytes)).
- **An answer past what its provider reads** names the setting that capped it, `ProviderOptions.MaxAnswerBytes` (or
  `MaxStreamBytes` for a stream), and its `Fix:`: raise it where the contract answers that much, else ask for less.

### Levee.Identity.Host
- **A code-only sign-in and a first-party grant end the count of wrong tries only with the sign-in:** the count was
  ended before the account's last checks (lockout, `CanSignInAsync`, a guest's account) on the Code page, and before the
  app's sign-in decision at the first-party grant, so a right code for an account that couldn't sign in, or one the app
  refused, still cleared it. It's ended once nothing else refuses, by the account's id while it still holds the address
  confirmed, unlocked, its security stamp as read, so a wrong guess counted as the code is spent never refuses it, and
  whichever lookup found the account (one another sign-in confirmed the address for meanwhile) its count ends alike.
- **`t.Subscopes("live", "test")`:** a third-party client (an MCP connector) acts at one of a partition's sub-scopes.
  Consent offers each sub-scope beside each partition the member belongs to (`acme`, `acme:live`, `acme:test`), and the
  delegate is held to the one key the member chose, compared exactly: a consent at `acme:live` reaches neither `acme` nor
  `acme:test`, and one in `acme` still reaches none of its sub-scopes. The member's role in the partition grants the
  words, read again on every call; the consent page and Connected apps name a sub-scope by its partition's name,
  `Acme (live)`, where the app names partitions, else by its key ([A sub-scope](docs/sign-in.md#a-sub-scope),
  [the decision](docs/decisions/a-delegate-in-a-sub-scope.md)).
- **`SignInMethods.SecondFactorBy(tokenProvider)`:** a password's second factor (`Passwords(secondFactor: true)`) is the
  code an Identity token provider makes, for an account that has enabled it: Identity's authenticator app
  (`TokenOptions.DefaultAuthenticatorProvider`, registered by Levee) or the app's own under the name it maps. Checked
  through the code challenge's tries, lockout and single use, bound to the account's stamp, completed as `pwd+otp`; an
  account without one set up is sent the declared code, or, with none declared, isn't signed in by its password, and the
  Register page makes no account by a password. A password with the provider enabled counts as a way in. Setting one up is
  the app's own page ([An authenticator app as the second factor](docs/sign-in.md#an-authenticator-app-as-the-second-factor),
  [the decision](docs/decisions/authenticator-app-codes-held.md)).
- **`CodeState.Authenticator`:** the Code page asks for an authenticator's code, with no address and nothing to send again.
- **A visitor past its hour's codes is told so, and keeps the code it was sent:** sending again past
  `CodesPerClientPerHour` no longer replaces the flow of the code already sent; a password's second factor and registering
  say so on their own page, and a registration refused so isn't kept
  ([the decision](docs/decisions/a-visitor-past-its-codes-keeps-its-flow.md)).
- **A code whose key the Host's key ring can't open is logged:** a Warning naming the fix, one key ring and one
  `SetApplicationName` on every replica ([Every replica](docs/deploying.md#every-replica)).
- **A sign-in store short of its newest migration refuses the Host's start**, with `Fix:` run the Tool
  ([the decision](docs/decisions/a-sign-in-store-checked-at-start.md)).
- **The second factor's code that locks the account sends the person to the Lockout page**, as the password that locks it
  does: the password already proved whose account it is. A sign-in code to an address still answers every wrong try alike.
- **The sign-in page and an external login read their scheme and its holder by key:** EF no longer warns of a
  `FirstOrDefault` without `OrderBy` as a Host with an external login serves its Login page.
- **A password's emailed or texted code is bound to the account as the password proved it**, as an authenticator's is: spent
  only while the account still holds the security stamp the password proved and isn't locked out, so a code entered as the
  account changes or locks signs no one in, and a wrong one counts only against the account as it was.
- **Every wrong password and code counts towards lockout:** in one statement, so two at once both count, and whether or
  not the browser waits for the answer, at a first-party client's verification too. The count ends with the sign-in, once
  every factor it asks is proved (the password alone, or the password and then its code) and nothing else refuses it.

### Levee.Mcp
- **An in-process `tools/list` is held to the caller's credential's access words, as `GET /ops` is:** a key or token
  limited to some words was shown every tool where the policy lists no one by caller (each call outside its words still
  refused). It's the same listing `GET /ops` asks, `cacheScope: private`
  ([What a caller is shown](docs/security.md#what-a-caller-is-shown)).
- **`LeveeMcpOptions.List`: a server beside the client lists each caller what the platform's `GET /ops` lists them.**
  A remote projection's `tools/list` showed every tool `Include` left, so a caller held to a partition was shown a
  `[Gated]` tool its flag hides there, or one the policy or an admission never lists to it, and the call was refused.
  `List` is handed the request a call's `Send` is (the credential's user, the request's services); only the tools its
  answer names are listed, `cacheScope: private`; a refused credential is never listed, and a `List` that fails or answers
  something else fails the listing, never shows every tool.
- **A refused `tools/list` says whose refusal it is:** every refusal answered JSON-RPC `-32603` (internal error), the
  caller's own too. It's coded as its HTTP status where the caller is refused, `-32603` only where the server failed
  ([Clients](docs/clients.md)).

### Levee.Plans
- **A flag the app's source answers is its answer:** a plan's `Flags` and `SetFlagAsync` hold where it answers null.

### Levee.Testing
- **A provider's wire answers a document:** `VendorWire.AnswersBody(status, contentType, bytes)` answers the next send
  with a body that's no record, byte for byte under its media type, for an action that reads it with
  `reply.Bytes(expectedMediaType)`: what `StandInAnswer.Body` is to a stand-in
  ([Vendor calls](docs/providers.md#a-document-read-as-its-bytes)).

### Levee.Web
- **The ended-session guard lets through only the methods Levee maps at the sign-out path (`GET`, `POST`):** an app's own
  endpoint on another method there ran with a session that had ended, as no one.
- **A live page on the app's own sign-in page spelled in another case stays there:** its stream told to sign in again
  compared the page's path by case, so `/app/LOG-IN` went to `/app/log-in` again and lost where it goes back to; it's
  matched unescaped and whatever its case, as the server routes it.
- **`LeveeWebPaths.SignInAgain`, the app's own sign-in page:** named (`AddLeveeWeb(o => o.Paths.SignInAgain = "/log-in")`),
  a browser whose session ended goes there rather than to the provider, `?returnUrl=` the page it was on under the web's
  path base: a page by a redirect, htmx by `HX-Redirect`, a live page by `levee:sign-in` and its recheck, and an htmx
  request the platform refuses as no one. The page, its GET and its POST, and the web's sign-in, guest start and same-site
  step it links to, answer a browser still sending the ended session's cookie as no one. `MapLeveeSignIn` stays mapped for
  the page's link to the provider, and refuses to start with a page that isn't a literal path of the web's own or is one
  of Levee's paths. Unset, nothing changes ([Webs](docs/web.md#in-production),
  [the decision](docs/decisions/the-apps-own-page-signs-in-again.md)).
- **An htmx request whose session ended goes back to its page behind a proxy that names the default port** (`Host:
  web.test:443`), where it went back to the web's root; and a live page whose path reads as another host's (`//host/…`)
  signs in again with no `returnUrl`, rather than one the app's page would have to refuse.

### Levee.Analyzers
- **LEVEE240** holds `IFlags.IsOnAsync<T>` to a `[Flag]` record, as it holds `IPlans.IsOnAsync<T>`.
- **LEVEE117** holds an `IFlagSource` as it holds an admission: nothing that acts, nothing that resolves services.
- **LEVEE017 says what the roles hold:** nothing that ships references a Tool, and a pipeline test may, to run its verbs in
  process ([the decision](docs/decisions/a-tool-verb-tested.md)).
- **LEVEE039 leaves a feature filter's own parameters to it:** Microsoft.FeatureManagement's `context.Parameters` in the
  method implementing the filter's `EvaluateAsync`, and what its `BindParameters` is handed, are the feature's definition,
  not a setting; the same filter's read of the app's configuration is still refused.
- **LEVEE127's `Fix:` for a vendor status names `AnswersBody`** for an action that reads a document as its bytes.

### Docs
- [A flag from the app's own flag service](docs/plans.md#a-flag-from-the-apps-own-flag-service), with a compiled source.
- **operations.md says what `GET /ops`' `metadata` holds; clients.md shows a remote MCP server's `Send` and `List`.**
- **An organization ended:** the platform's write closing an organization with Levee's rows and the app's, compiled
  ([Security](docs/security.md#an-organization-ended)).
- **A Tool's verb, tested** ([Testing](docs/testing.md#a-tools-verb-tested)): the Tool's own code run in process from a
  pipeline test that references it.
- **The authenticator enrollment page leaves its cache headers to antiforgery:** it set `Cache-Control: no-store`, which
  the antiforgery token it hands out overrode with `no-cache, no-store`, logging a warning on every GET.
- sign-in.md: the enrollment page's routes, under `LeveeIdentitySession.Scheme`, finding the account by its `sub`, its key
  labelled with the person's email; a later password's challenge ends an earlier one for the same authenticator or address.
- web.md: the app's own sign-in page's GET, and which endings redirect (`SignOutAsync` doesn't).
- admin.md: what app code sending `levee.credentials.*` is answered.
- **The decision record, honest:** every decision a later one supersedes opens with what superseded it, whole or in part,
  its status kept as history, and the site's decisions page names the successor beside it; a check refuses one that
  doesn't. Overtaken holds are restated: built (a person signed in from a command line with no web, 0.16.0; several webs
  registered by the Tool, 0.14.0; development sign-in codes, captured in dev's inbox, 0.16.0), narrowed (a quota's limit
  per client), or given their current reason (Oxbow's client-only mode; `StartAsync`'s one refusal, thrown). New: a
  Host that declares no sign-in method signs no person in (declined); every start refusal an upgrade answers, folded into
  one `Fix:` (held). Stale text in held decisions reworded, and the `Levee.` package prefix reservation moved to
  RELEASING.md.
- **A sign-in feature is a port an external provider can satisfy, or says it's Levee.Identity's alone:** a principle.
- **Public MCP tools:** a compiled example of a tool the product names, in its Projection, sending its operation
  through the `Dispatcher` and answering a failure with `ProblemView.From` ([Clients](docs/clients.md#public-mcp-tools)).
- **An authorization-code provider's stand-in needs a certificate the machine trusts:** its token endpoint is reached on
  Levee's own transport, never the provider's handler ([Connections](docs/connections.md)).
- **A Composition change needs a restart** under `dotnet levee dev` ([Known limits](docs/dev.md#known-limits)).
