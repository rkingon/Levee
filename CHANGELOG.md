# Changelog

## 0.18.1 (2026-12-18)

Staff through any MCP client: the platform's staff connect any client a member could (Claude's or ChatGPT's connector, a CLI) to run Levee's administration and the app's, each connection begun by a fresh sign-in of its own, lasting as long as the app sets and refreshing only where it says, its words selected by the staff member, each destructive call approved and each credential taken once on the Host's own pages. Every security decision of Levee's now reads the credential its own scheme validated, before the Host's authentication code sees it: the caller an entry point maps, a consent's session, the provider's own pages, an external sign-in and a sign-out, member paths hardened alongside staff's, with a documented boundary of what Levee defends and what the Host's own code is trusted with ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)). A staff connection's standing is held in one lock domain with the calls that spend under it, so a revocation commits before a write or after it. Hosts and the Tool refuse a schema 0.18.0's upgrade never ran, naming the migration that fixes it. Its breaks are deliberate, each with its Fix: an authentication service, policy evaluator or antiforgery data provider registered after Levee's refuses the start; MCP over the legacy SSE transport maps no one; a Levee scheme's result put in the place of an endpoint's own is answered 401 ([From 0.18.0 to 0.18.1](docs/deploying.md#from-0180-to-0181)).

**Upgrading:**

- **A caller is made of what Levee's own scheme validated, whatever the Host's pipeline does after it:** `/ops`,
  `MapLeveeApi`, streams, MCP and its resource gate, and a Host's `MapLeveeConsent` hand the app's mapping a view of the
  request whose user is the validated token's (or the consent session's) claims alone, and hold what the mapping makes to
  that credential: its subject, and a key's scope, words and holder, a delegate's client, a parent client's parent.
  Nothing to change for a Host that maps as the scaffold and the docs do. A Host that does any of these sees 401 where
  0.18.0 mapped a caller, each fixed where it's written:
  - an `IClaimsTransformation` that renames or rewrites a Levee token's caller, expecting the mapping to read it: keep the
    transformation for the app's own reads (it still shapes `http.User`); the caller is the token's;
  - middleware that sets `http.User`, or puts a result it copied or built in the request's place, after Levee's scheme
    authenticated: authenticate by a scheme instead, and let the endpoint's policy name it;
  - a policy naming a Levee scheme beside another that also succeeds on the same request: name one scheme where a Levee
    token is meant;
  - a mapping that makes a record wider than its credential (an API key or a delegate mapped to a plain member): make the
    record the credential's kind, its `[SignedIn]` shape;
  - its own `IAuthenticationService` or `IPolicyEvaluator` registered after Levee's: the start now refuses; register it
    above `AddLeveeHost(...)` (and above `AddLeveeDevelopment()` / `AddLeveeApiKeys()`), where Levee wraps it. A policy's
    choice among several schemes is read only from ASP.NET Core's own `PolicyEvaluator`: under an evaluator of the app's
    (a decorator around it included), an endpoint whose policy names a Levee scheme maps no one; leave policy evaluation to
    ASP.NET Core's and put what the decorator did in middleware or a requirement;
  - MCP over the legacy SSE transport, or with `PerSessionExecutionContext`: each call is answered no one; use the
    streamable HTTP transport with its default per-request execution context.
  A refused Levee credential in an endpoint's authentication now refuses the request even where another scheme succeeded.
  Conversely, an endpoint whose policy names only the app's own scheme (an app JWT beside Levee.Identity) maps by that
  scheme even where Levee's default scheme refused the same bearer token, whether or not the app's handler saves it;
  0.18.0 answered that request 401.
  No schema or wire change. While 0.18.0 and 0.18.1 Hosts serve side by side, a provider page (sign-in, consent, account,
  staff pages) rendered by one and posted to the other is refused as an expired form and asks again: 0.18.1 binds those
  forms to the sign-in that rendered them.
- **Only the endpoint's own authentication is its caller:** on an endpoint authenticating by the default scheme, a result
  of another of Levee's schemes the Host authenticates and puts in the request's place (as its `IAuthenticateResultFeature`
  or as `http.User`) maps no one, answered 401. Fix: name the scheme in the endpoint's policy
  (`RequireAuthorization(new AuthorizationPolicyBuilder(scheme).RequireAuthenticatedUser().Build())`), or make it the default.
- **Beside Levee.Identity, an antiforgery data provider of the Host's registered after Levee's refuses the start:** it
  would replace the binding of the provider's forms to the sign-in they were rendered for. Register it above
  `AddLeveeHost(...)`, where Levee keeps its data beside the Host's own.
- **Under a policy evaluator of the Host's, an endpoint whose policy names no scheme maps no one where the default is
  Levee's or one of Levee's schemes answered or refused a call the evaluator itself made**, as one whose policy names a Levee scheme already did,
  though the evaluator hands back the default's own result: leave policy evaluation to ASP.NET Core's.
- **A credential Levee's scheme refused in any policy evaluation of an endpoint's run refuses the request**, an evaluation
  the Host makes for its own ends (in middleware, an authorization result handler) included, though the endpoint's own
  policy names only the app's scheme, and one naming no scheme the Host evaluates makes the default's refusal count: a
  request presenting a token it means to be read by the app's scheme alone sends it where no Levee scheme is evaluated.
- **A Host consent read by `Levee.Identity.Session` binds its form to that sign-in:** while 0.18.0 and 0.18.1 Hosts serve
  side by side, a consent form rendered by one and posted to the other is refused as expired and asks again.
- **The Tool's refusal of a schema 0.18.0's upgrade didn't reach is one line:** its Fix is in the error's message now,
  not its hint, so a Tool that lets the exception go shows it on its first line. The scaffold's Tool catches what Levee's
  grants raise, says it as one line and exits 1; an existing Tool can do the same around its grants' command
  (`catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.RaiseException)`, writing
  `refused.MessageText` and any `refused.Hint`, then `Environment.ExitCode = 1`).
- **The Tool refuses a schema 0.18.0's upgrade didn't reach:** where a `Levee018` was recorded without
  `UpgradeLeveeSchema()`, the 0.18.1 Tool's `LeveeSchema.Grants` now fails the deploy with the Host's start refusal and
  its Fix (a new owner migration whose `Up` is `migrationBuilder.UpgradeLeveeSchema()`), before any 0.18.1 Host rolls;
  nothing its transaction ran is kept (the scaffold's modules and grants), so the 0.18.0 Hosts keep running until the new
  migration and the Tool run again. A schema the upgrade reached, or one made fresh, needs nothing.
- **Staff connect any MCP client (`t.Staff()`, `.LeveeStaffAccess(...)`):** in 0.18.0 `t.Staff()` failed the build
  (LEVEE180) and both refused the Host's start; 0.18.1 takes them. To turn them on, first run the 0.18.1 Tool's install (as
  every upgrade does, connector or not) and roll every Host that validates, introspects or revokes tokens or consents, and
  every queue worker, to 0.18.1; then compose `o.ThirdPartyClients(t => t.Staff(...))` beside `o.Staff()` on every replica
  that serves the provider before staff connect, mark the resource's staff words with `.LeveeStaffAccess(...)`, write the
  `[SignedIn(Caller.StaffDelegate)]` record LEVEE180 asks for, and answer `SignInAs.Staff` for a third-party client in the
  sign-in decision ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)). A 0.18.0 Host
  refuses a staff delegate's token, and a replica not taking them refuses a connection's code or refresh token for good.
  Whatever a 0.18.0 Host revokes of a staff connection, its consent (Connected apps) or its authorization as it refuses
  the connection's refresh, it revokes the authorization and tokens alone, leaving the connection's standing row live:
  its tokens are dead, but a credential's receipt it asked for before can still be taken by its staff member until the
  receipt or the connection runs out, so turn staff connections on only once no 0.18.0 Host serves. A staff member's client connected as a
  member before the app answers `SignInAs.Staff` is refused at its next code exchange or refresh, its consent revoked: they
  connect it again, selecting staff words; grant the `[SignedIn(Caller.StaffDelegate)]` record its words in the access
  policy as staff's are. An app that doesn't take staff connections changes nothing.
- **Sign-in's module is at schema 3:** run the 0.18.1 Tool's install, as every deploy does, before rolling 0.18.1 Hosts;
  a 0.18.1 Host refuses a database at schema 2 with the start's Fix, and a 0.18.0 Host on the upgraded database runs as
  before (its functions keep their signatures and what they answer; 0.18.1's are new ones beside them). Nothing in the app
  changes.
- **A grant revoked from a call another call's handler sent no longer waits:** where a call in flight holds the grant,
  `IStaff.RevokeAsync` throws, answered `conflict`, nothing revoked (it waited up to 5 seconds, then answered
  `store.contention`). Revoke from a call of its own, or send it again once the holding call returns.
- **A Host refuses a schema 0.18.0's upgrade didn't reach:** where `levee_policies_read_once()`, which
  `UpgradeLeveeSchema()` installs, isn't in Levee's schema, the Host's start names it (a `Levee018` migration recorded
  without the call left the policies reading per row, and 0.18.0 started on it unnoticed). Before rolling 0.18.1, add a
  new migration as the owner (`dotnet ef migrations add LeveeUpgrade`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` for a schema of the app's) and run the Tool
  as every deploy does; the applied empty migration isn't run again, so the call can't go in it. A schema 0.18.0's
  upgrade reached, or one made fresh, needs nothing; a 0.18.0 Host on the upgraded schema runs as before
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).

### Levee
- **A mapping is held to the credential it maps:** under a token Levee validated, the generated mapping makes no one of a
  user other than the one it was handed, and any mapping's record must be within the credential's kind and limits.
- **A mapping supplies no sign-in of its own:** a record taking a `string SessionId` holds only the one its credential
  names, and is made only of a credential naming one, as the generated mapping makes it; one whose `SessionId` is optional
  holds none where the credential names none.
- **A staff connection's write holds it:** every write through a client staff connected holds the connection's standing
  and grant from before its admissions to its commit, its deadline read again as its handler starts: a revocation commits
  before (`unauthenticated`, nothing written) or after.
- **A staff connection's repeat past its deadline is refused:** a call sent again under the same idempotency key through a
  staff connection, whose deadline passed as it waited on the first, is answered `unauthenticated` as any call past it,
  never with the first call's result.

### Levee.ApiAccess
- **A receipt asked for through a staff connection is issued and redeemed with the connection held,** its deadline read
  after the write: past it, nothing is issued or minted and the receipt stays open
  ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).

### Levee.AspNetCore
- **A consent's callback keeps the browser's antiforgery cookie:** the vendor's return, finished, declined or refused, replaces
  no antiforgery cookie the browser holds, though the app's middleware minted a token for that request, so a form open in
  another tab still posts.
- **An entry point maps the authentication its endpoint actually used:** the default authentication or the endpoint's
  own policy as ASP.NET Core's evaluator ran it, observed as it ran; a result copied, built, renamed or merged with
  another success, or a user set in its place, maps no one, never the claims it carries.
- **A Development token's member fields are its own claims as the form gave them**, whatever a transformation makes of
  them; staff only in 0.17's shape, as before.
- **A request's credential is its own:** each call through the authentication service, and each answer of Levee's
  schemes, belongs to the request it authenticated, and a request maps only an answer its own call made of its own
  credential. An authentication service of the Host's that answers one request with another in flight's (asking it
  within this request's call, or handing over what it answered, as it is or renamed) never maps the other request's
  credential: the request maps no one, or its own credential where its own call answered it.
- **An endpoint maps only what its authentication evaluated:** the default authentication's answer, or the endpoint's
  policy's; another scheme's answer of Levee's, or a user one of Levee's schemes answered, put in its place maps no one.
- **A Levee scheme's answer is the one its own handler gave:** a result for one of Levee's schemes that another of them
  answered (an authentication service of the Host's asked for one, answering directly with another's) maps no one.
- **A user one of Levee's schemes answered, or a result bearing anything of Levee's, set where the endpoint's policy
  authenticated no one, maps no one**, never the anonymous caller; a call for the default as it was, answered with another
  scheme's answer, is no app's own.
- **A Levee refusal in any evaluation of an endpoint's run refuses it**, whatever the Host evaluates around the endpoint's
  own (middleware's, an authorization result handler's, on an endpoint allowing anyone), one naming no scheme handing on
  the default's refusal; otherwise the endpoint maps the evaluation of its own policy as authorization combines it, never
  one the Host makes of another, and a run an error handler or a status page makes is selected of its own alone.
- **A mapping reads the credential's properties as its scheme answered them** (its expiry, its token, OpenIddict's token
  principal), as 0.18.0's did.
- **The start refusal's Fix writes `host.ApiKeys(asDefault: true)`** where API keys are the Host's default scheme, as
  the Host composed them.
- **An authentication service or policy evaluator registered after Levee's** refuses the start with the Host's own
  composition in its Fix (its `AddLeveeHost` parts, `AddLeveeDevelopment()`), and each type's own lifetime:
  `AddScoped` for `IAuthenticationService`, `AddTransient` for `IPolicyEvaluator`. The evaluator's Fix says a request one of
  Levee's schemes answers maps no one where an evaluator of the app's evaluates the endpoint's policy, and leads with
  leaving policy evaluation to ASP.NET Core's ([startup checks](docs/reference/startup-checks.md)).
- **A Host consent's form begins for its session whatever the Host minted before it:** a form whose page the Host's
  middleware minted an antiforgery token for earlier in the request (for the user a group's or fallback policy merged) is
  minted again for the session, paired with the cookie that request read or issued (never a second one), so it no longer
  answers 400 as expired when posted at once.
- **A consent's same-site step replaces no antiforgery cookie, whatever minted one before:** a browser arriving from another
  site without its Strict cookie keeps the one it holds, though the app's middleware minted a token for that request.

### Levee.Cli
- **The scaffold's Tool fails a refused deploy with the refusal's one line and exit code 1**, not an unhandled exception.

### Levee.EntityFrameworkCore
- **`LeveeSchema.Grants` raises its refusal of an un-upgraded schema with the Fix in the message**
  ([Postgres](docs/postgres.md#the-runtime-role)).
- **`LeveeSchema.Grants` refuses a schema without 0.18.0's upgrade** (`levee_policies_read_once()` missing, the schema
  from 0.15.0 on), before it changes anything, as the Host's start would
  ([Postgres](docs/postgres.md#the-runtime-role)).
- **The start refuses a Levee schema without 0.18.0's upgrade** (`levee_policies_read_once()` missing), its Fix a new
  owner migration calling `UpgradeLeveeSchema()` ([startup checks](docs/reference/startup-checks.md)).

### Levee.Identity
- **A staff connection's standing is held where its calls run:** a row per connection in the app's database (its
  consent's terms as granted), kept as the consent is made and ended before any revocation Levee makes of it; a call
  spending under the connection holds that row and its grant for share in its own transaction, so a revocation commits
  before it reads them or after its write, and Postgres sees every wait between the two
  ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).
- **A destructive call kept for approval is kept under the same holds:** a revocation commits before (nothing kept, no
  receipt) or after; from a session, one live grant of theirs is held; an approval's lifetime is read again as it's spent.

### Levee.Identity.Host
- **The provider's pages, a consent's session, an external sign-in's callback and a sign-out read what the browser
  presented**, its cookie's account, properties and freshness taken together before the Host's transformation; Password,
  Passkeys and Logins read their freshness from that same ticket; the external callbacks read the provider's ticket as
  Identity's external cookie answered it; a sign-out reads the `id_token_hint` as the provider accepted it.
- **The provider's forms are bound to the sign-in they were rendered for:** one posted after the browser signed in as
  someone else is refused.
- **A member delegate's stream ends once its consent is revoked**, as a staff connection's does.
- **The resource gate reads what dispatch maps**, and a call buffered before it is still held to its 1 MiB (413).
- **The provider's pages read the cookie the browser presented whatever the Host's validation event does:** its ticket is
  copied as the cookie's handler reads it (from its data format, or its session store), before any validation event runs,
  so a Host that replaces the cookie's `OnValidatePrincipal`, Levee's with it, changes no account Connected apps, consent,
  device approval, account changes or the staff pages act for; the same holds for the external callback's ticket. A Host
  that replaces it still takes over what Levee's refused (an ended sign-in, a moved guest, a stale security stamp), except
  on the staff pages.
- **The staff pages check their sign-in themselves:** Approvals and Credentials act only for a sign-in not ended, its
  security stamp still its account's, the account able to sign in, read from the cookie as its handler read it, whatever
  the Host's validation event checks; under one that checks nothing, an ended staff sign-in approves no call and takes no
  credential.
- **A Host consent's form is bound to the sign-in its session read**, as the provider's pages' are, a token the Host mints
  before the route runs included: one rendered before the same person signed in again is refused as expired.
- **A member's or staff member's consent answered under another request user says so:** where the consent's form doesn't
  verify and the request's user (`http.User`) isn't the account its sign-in cookie presented, the refusal's description
  names that mismatch, with its Fix, in place of "That consent isn't one waiting for your answer."
- **Staff through any MCP client is on:** `t.Staff()` and `.LeveeStaffAccess(...)` compose as written
  ([the decision](docs/decisions/staff-through-any-mcp-client.md)); the startup checks refusing them are gone.
- **What a call stands on, its clock read last:** a connection's deadline is read after the last wait of what spends
  under it, and again as a destructive call's handler starts; past it, nothing runs, nothing is kept, and the approval
  stays for the retry. Each token's use also refuses a connection whose row has ended.
- **Every revocation Levee makes of a staff connection's consent ends its row first:** the Connected apps page,
  `IConsents.RevokeAsync`, a reconnection replacing it, its client revoking its refresh token, and the sweep forgetting
  its client. From inside a call it waits at most 5 seconds for a call holding it, and not at all from a call another
  call's handler sent: refused `conflict`, nothing revoked.

### Levee.Mcp
- **Each message maps the HTTP request it came on:** a refused or unattributable credential is no one for listing and
  calling alike; one whose request is gone (per-session execution, legacy SSE) is no one, never anonymous.

### Levee.Analyzers
- **LEVEE180 is the record-shape rule again for `t.Staff()`:** a Host taking staff connections whose mapping can make no
  `[SignedIn(Caller.StaffDelegate)]` record doesn't build, told the record to write
  ([LEVEE180](docs/rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)); 0.18.0's message saying
  `t.Staff()` arrives later is gone.

### Docs
- **The connections guide says what a Host consent's token is bound to:** under `Levee.Identity.Session` (or an alias of
  the app's forwarding to it), the person and that one sign-in of theirs; under a scheme of the app's own, the person. And
  its stated limit: the app's own page the vendor's return lands on is the app's, where middleware minting a token on
  every request may replace the browser's cookie as any link from another site would.
- **What Levee defends against** (security) and the decision
  [Every decision of Levee's reads what its own schemes answered](docs/decisions/levee-reads-what-its-own-schemes-answered.md),
  which supersedes 0.18.0's trusted-pipeline boundary.
- **The trusted-pipeline decision states what 0.18.1 defends and what it assumes**
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)): Levee.Web's session evidence is a
  stated boundary, and the passkey ceremony's state a stated assumption.
- **The Host's own authentication code is assumed, not defended**
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)): an authentication service it registers
  before Levee's, and the authentications and policy evaluations its own code makes with the user or result it then sets,
  can choose among the genuine credentials Levee's schemes validated for a request but never make one, so forged claims
  never reach a mapping; neither is refused at start, where legitimate decorators and middleware are.
- **From 0.17.2 to 0.18.0:** `dotnet levee catalog <Host project> --write` records the modules' `levee.*` operations
  before the final `dotnet levee check`; in 0.18.0 `t.Staff()` fails the build (LEVEE180) while a mapping's
  `.LeveeStaffAccess(...)` refuses the start; a `Levee018` recorded without `UpgradeLeveeSchema()` passes 0.18.0
  unnoticed and is refused from 0.18.1 ([deploying](docs/deploying.md#from-0172-to-0180)).
- **The security guide says what a renaming transformation does** (the caller stays the one Levee validated), the staff
  connector's section that a Host's consent maps its route's named session whatever a policy merges beside it, and the
  anonymous-endpoint, changing-provider limit.
- **Another request's credential is stated exactly:** where the Host's authentication service answers one request with
  another in flight's, the request is never mapped as the other's: no one, or its own credential where its own call
  answered it (the notes said 401 alone).
- **The Tool's refusal of a schema 0.18.0's upgrade didn't reach** reads true from the Tool and the Host alike: the deploy
  stops there, and the Host doesn't start.

## 0.18.0 (2026-12-17)

The age of the admin: the platform's staff administer an app through Levee's own operations, the platform's staff's alone, through `/ops`, the client and MCP: organizations, their members and invitations, credentials, jobs, a vendor's and a tenant's deliveries, drains and the audit, each destructive change a call the staff member approves before it runs. A module of Levee's is activated by composing it: a Host activates and maps the Host sides it references through its generated `AddLeveeHost` and `MapLeveeHost`. Every policy of Levee's reads each of its calls once a statement, so every reader of the database runs 0.17.2 before 0.18's migration. An organization's members write its own rows at its level; a user's consent with a vendor is mapped by one call; a captured provider starts in Development with no key set; and a subscription can resume where its reader was. Staff connecting through any MCP client arrives in 0.18.1: in 0.18.0 a Host composing it refuses to start, and the Host's own authentication pipeline is a documented trusted boundary.

**Upgrading:**

- **Breaking: a user's consent is mapped by one call** ([a consent mapped by one call](docs/decisions/a-consent-mapped-by-one-call.md)).
  `LeveeConsent.Begin` and the callback-only `MapLeveeConsent(callback, finish[, caller])` are gone (LEVEE253 names each
  call that no longer binds). The form's page, its begin and the callback become one call at the form's path:
  `app.MapLeveeConsent<YourFormPage>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant), "/connections/drive/callback", callback => new ConsentDrive(callback))`
  in a web, a Host's with `LeveeIdentitySession.Scheme, LeveeSignIn.Principal` after it. Delete the begin's
  `MapPost(...).DisableAntiforgery()` route and the form page's own `MapGet`; the begin is the operation the old route
  built, returned from what the route binds. The form's page becomes a `LeveePage<ConsentFormState>` rendering
  `<PostForm To="@State.Connect">` (or, where `State.Connect` is null, a link to `State.Continue`); a Host naming none
  gets Levee's plain form. A second form beginning the same consent is `.Form<YourOtherFormPage>(path, begin)` on the
  first call. A Host's begin and callback take the session's scheme and mapper only: a Host that passed a delegate
  (`Func<HttpContext, Principal?>`) names its cookie's scheme and maps its `ClaimsPrincipal`. A refusal is answered by the
  app's page, which the start requires: a web's `o.Pages.ConsentRefused<YourConsentRefusedPage>()` where it composes (as
  since 0.17), a Host's `services.AddAntiforgery()` or `services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>())`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **The form moves to the page's own address:** its begin is a `POST` to the form's path (no `/connect` beneath it), and
  a consent with no `returnUrl` comes back to the form's page, no longer the mount's root
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A consent's callback is one literal path of its own:** a template callback (`/vendors/{vendor}/callback`), one under
  a group whose prefix has a parameter, or one two consents map refuses to start; and a begin whose vendor redirect URI
  isn't the callback the call maps answers `NotBegun` 500 with nothing set (logged `ConsentCallbackElsewhere`). The
  callback's path, its cookie and attempts are unchanged, so a consent begun before the deploy finishes after it
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **The query name `levee-consent-step` is Levee's** on a consent's form page (its same-site step)
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A pipeline test's database makes the drains the app declares, no longer the modules it composes:**
  `LeveePostgres.StartAsync` made a `drain` role and granted it wherever `Modules` held Levee.Events. Now a fixture whose
  Host declares a drain sets `Plan = LeveeOwnerPlan.Of(registered)` beside `Modules` (`registered` the Composition's
  registration on a collection of its own, `new ServiceCollection().Add<YourApp>(configuration, environment)`, as the
  Tool calls it), and one whose drain reads on `d.ConnectionString = postgres.Drain` sets `DrainRole = "drain"`. A Host
  given neither doesn't start, its drain's check naming `LeveePostgresOptions.Plan`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A pipeline test's database that installs the modules says its drains (LEVEE211):** set
  `Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)` beside `Modules` where the Host under test declares a drain,
  `DrainRole = "<yourDrainRole>"` for one kept on a connection string, or `DrainRole = null` where none runs
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Staff are made of a token Levee validated, never of claims:** the generated mapping makes a `[SignedIn(Caller.Staff)]`
  record only of the credential Levee.Identity's validation (or Development's `AddLeveeDevelopment()`) kept with the
  request, for the result one of Levee's entry points maps (`/ops`, `MapLeveeApi`, MCP, `MapLeveeConsent`). A Host whose
  own authentication scheme names `levee_caller=staff` now makes no one there, answered 401 naming why. A route of the
  app's own calling `LeveeSignIn.Principal` outside those entry points gets null for staff, and the route answers it as it
  answers no one: Levee answers nothing there. Fix: authenticate staff with Levee.Identity's tokens and map the caller
  where Levee maps it, `app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User))` or a route under `MapLeveeApi`;
  a web whose staff sign in by its cookie sends the access token its sign-in saved with each call to the Host
  (`await http.GetTokenAsync("access_token")` as the `Authorization` bearer, as `docs/sign-in.md`'s
  `ForwardAccessToken` does), never its own claims ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A Host that replaces the request's user replaces its caller:** `http.User = ...` after authentication drops what the
  token was validated as, so the user set is its own claims' caller, never staff. Fix: to keep the token's caller, set
  the request's result instead (`IAuthenticateResultFeature.AuthenticateResult`, a clone of it included), which sets its
  user with it ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A Development token is staff as 0.17 read it:** `levee_caller=staff` and `sub` once each (their claim names in any
  case), and no `levee_scope`, `levee_parent`, `levee_client`, `levee_access` or `levee_holder`; one naming any of those
  is no one, as it was ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A composition delivering a partition's invitations delivers an organization's (LEVEE212).** Where Levee.Invitations
  is composed, `o.Invitations(i => i.Deliver(...))` without `DeliverToParents` fails the build where the build sees the
  whole configuration (the start already refused it): declare the organization's email beside it,
  `.DeliverToParents(invite => new <YourSendOrganizationInvitation>(invite.Id, invite.Address, invite.Partition, invite.Role, invite.Expires, invite.InvitedBy))`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A Fix's type argument the app names is written as a name:** `ConsentRefused<YourConsentRefusedPage>()`,
  `MapLeveeConsent<YourFormPage>(...)`, which compiles once the app declares that type, where a Fix wrote the
  placeholder's brackets doubled (`<<YourConsentRefusedPage>>`)
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Staff through any MCP client arrives in 0.18.1:** a Host composing `o.ThirdPartyClients(t => t.Staff())`, or
  `.LeveeStaffAccess(...)` on a resource, doesn't start, its message saying so and the fix: take it out, and keep staff on
  their own sign-in at the Host, where Levee's administration, the Approvals page and the Credentials page are theirs.
  A member's third-party clients are unchanged ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client),
  [From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **An organization's members write its own rows at its level.** A
  member's rename of their organization, or of one of its projects, was a write in no scope handing a platform write to the
  system as them (an `IPlatformRenames`-style port, `SystemPrincipal(member)`, the role read under a lock of the app's own).
  Replace it with a write at the organization's level: `[Operation("organizations.rename", "<your-access>", Level =
  ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]` on an `IParentScopedOperation` input
  naming the organization, whose handler loads and changes the row itself; the role the member holds there grants the
  access, and the database holds the membership to commit, so drop the app's own lock and role read. Open each table it
  writes with `migrationBuilder.EnableScopeParentWrites("<table>", "OrganizationId")` in place of
  `EnableScopeParentIsolation` (on the projects' table naming each project's organization, its parent column: a member
  renames a project there and never makes, moves or removes one). Delete the platform twins (`*_for_member`) and the port
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Order:** run this release's `UpgradeLeveeSchema()` first, and every Host, worker and image the app could roll back to on
  0.18.0, before the migration that opens a table: an earlier Host's write at an organization's level writes none of its
  rows, and an earlier Host proving that table (an inbound connection, a sealed row) refuses it. Tables left under
  `EnableScopeParentIsolation` keep their policies, and an earlier Host proves them as before
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **An app's own policy** that admits a transaction by `levee_parent()` now admits a member's tracked save at an
  organization's level, which Levee refused before it reached the database: check what it admits
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **The audit at an organization's level:** once `UpgradeLeveeSchema()` runs, an organization's members read, at its level,
  the audit records of writes made there, those from before the upgrade included (its membership and invitation changes,
  their inputs redacted as kept), as a partition's members read its own; no project and no caller held to the
  organization by its credentials reads them ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **LEVEE124**'s title and anchor are now "A parent's level reads, or writes the parent its input names": update a link to
  `#levee124-a-parents-level-reads-and-writes-only-its-memberships`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Every reader of the database on 0.17.2 first:** each Host, worker and the image a rollback would deploy runs 0.17.2
  before the 0.18 owner's migration runs. The migration moves the tables' policies to a form 0.17.2 reads and 0.17.0 doesn't:
  on a moved database a 0.17.0 Host refuses its own tables at its start, and one already running fails closed where it
  reads a table's policy, binding a sealed row, an OAuth grant or a child to its root, while what reads none (a consent
  begun) still runs. No Tool can see the fleet, so this is the deployment's to hold
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A new migration of the app's runs `migrationBuilder.UpgradeLeveeSchema()`:** it moves each policy one of Levee's
  installers wrote (0.15.0 to 0.17.2) to read each of Levee's calls once a statement, in the migration's transaction, so a
  failure leaves every policy as it was (applied as a script, `psql -1 -v ON_ERROR_STOP=1`, never statement by statement). The
  move is the catalog's, no row rewritten, but altering a policy takes its table's `ACCESS EXCLUSIVE` lock until the
  migration commits: each table with a policy of Levee's waits for the transactions reading it and holds back the ones after
  it until then, so run it where a pause of the app's reads is fine, with a `lock_timeout` where a long reader could hold it.
  A policy of the app's own under Levee's name is left as it is, unless it's exactly what an installer of Levee's wrote: that one
  is moved too, admitting what it did. From 0.17.0 or 0.17.1, the same migration fills the
  ledgers' keys too, computing each once ([From 0.17.1 to 0.17.2](docs/deploying.md#from-0171-to-0172),
  [From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A child read through its root is compared as Postgres stores both policies, no longer as they print:** a policy of the
  app's that reads a column's type (`tenant > 0`, `pg_typeof(tenant)`) over a child's scope column of another type than its
  root's (a bigint under an integer) is now two policies, which 0.17.1 and 0.17.2 held where they printed alike; the Host
  refuses to start, naming the policy and the types to move. Fix: in a migration, drop the child's policies, move its
  column to the root's type and make them again, or write the app's policy so it reads each column's text
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A child replayed from SQL a 0.17 CLI printed** (`dotnet levee db isolate`, pasted into a migration) under a root this
  release installed is refused at the start until the release's `UpgradeLeveeSchema()` migration, later in the chain,
  moves it with the rest ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **An organization's invitation needs its own delivery where a partition's is declared.** A Host serving the staff's
  `levee.invitations.invite` with `o.Invitations(i => i.Deliver(...))` alone no longer starts, and an organization's
  invitation made by any write is refused rather than made and never sent: declare its email apart,
  `i.Deliver(...).DeliverToParents(invite => new <YourSendOrganizationInvitation>(...))`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A caller founding an organization holds every word the top role grants:** without them `levee.orgs.found` answers
  `access.beyond_issuer`. Inviting needs the words of the role invited, not the top role's: a caller holding `member`'s
  words invites a member, and only one holding the top role's invites an owner (`levee.invitations.invite` answers
  `access.beyond_issuer` otherwise) ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A Host activates and maps the Host sides it references through its generated `AddLeveeHost` and `MapLeveeHost`:**
  `builder.Services.AddLeveeIdentity(configuration, environment, o => …)` becomes
  `builder.AddLeveeHost(host => host.Identity(o => …, auth => auth.AddGoogle(…)))`; `.AddLeveeApiKeys()` becomes `o.ApiKeys()`
  (`o.ApiKeys(asDefault: true)` where Levee.Identity isn't served and keys are the default scheme); each
  `app.MapLeveeWebhook<TSource>(pattern[, root])` becomes `o.Webhook<TSource>(pattern[, root])`; and `app.MapLeveeIdentity()`
  becomes `app.MapLeveeHost()`, after `UseAuthentication()` and `UseAuthorization()`. A Host that keeps a side's own call fails
  the build with where its choices go (LEVEE196). A worker or a Tool that references no Host side, or a Tool that references
  Identity's for `LeveeIdentitySetup`, changes nothing ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A drain names its login, and the Tool grants the drains the app declares:** `d.DataSource = _ => LeveeDataSource.Create(configuration,
  environment, "drain")` becomes `d.Login = "drain"`. In the Tool, call the Composition's registration on a collection of its own as
  a Host does (`var registered = new ServiceCollection(); registered.Add<YourApp>(configuration, environment);`), and replace
  `LeveeSchema.DrainGrants(drain)` with `LeveeSchema.Drains(roles)`, the roles the settings give each login of
  `LeveeOwnerPlan.Of(registered).DrainLogins`, in the grants' transaction after `LeveeSchema.Grants`. An app with no Composition
  keeps its drains' grants by hand, or moves its registration into one. Its first run reads the drains an earlier release granted, and a role no drain names any
  longer loses what a drain's grants gave it. A login left in the settings grants nothing. A drain kept on a connection string or a
  data source of its own is granted by the owner by hand, as before. `dotnet levee dev` grants and takes back no drain itself any
  longer, since a reference to `Levee.Events` declares none and which drains the app declares is the Tool's to read: a Host
  that declares a drain doesn't start until the Tool grants it, and a drain granted before is left as it is
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A module's sender is granted its deliveries by the module:** the policy arms
  `("<your-access>", { Subject: InvitationSender.Subject, Kind: SubjectKind.System }) => null` and the same for `WebhookSender` are no
  longer what grants them; the module grants each sender the delivery operations configured for it (`ModuleGranted`) and refuses it
  anything else, whatever the policy grants by kind. Keep the `_ when request.ModuleGranted => null` arm, and take the sender arms
  out (they grant nothing more now); refuse a delivery in an arm above to veto it. A delivery's handler that sends another of the
  app's operations as the sender (`context.Principal`) is refused it now (`access.not_granted`): send that operation as the platform
  where the app composes, behind an interface the handler takes, which a Composition class implements by sending through the
  `Dispatcher` as `new SystemPrincipal("<your-sender>")` (a handler making it fails the build, LEVEE021), and the policy grants
  that subject the operation ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **An operation or access word beginning `levee.` is Levee's now:** a module of Levee's own contributes its operations under
  `levee.<module>.<verb>`, granted by `levee.<set>.read|write`, so an app's operation named `levee.…` or `levee_…`, or declared
  with a word `levee.…`, fails the build (LEVEE261). Rename it for the app's own area and keep its old name's clients in mind
  (`dotnet levee diff`; [From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Two operations sharing an MCP tool's name fail the build:** `a.b_c` and `a_b.c` are one tool (each dot an underscore), and
  failed only where the app served MCP; now every composition root, Contracts project and web refuses them (LEVEE103), and a
  catalog made at run time at start, naming the type and assembly of each. Rename the newer one
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A module's operations are the platform's staff's:** where an app composes a module of Levee's own that contributes
  operations (the admin operations of 0.18), its catalog, `GET /ops` and MCP hold them, refused `access.staff_only` to anyone
  but staff before the access policy is asked. Staff are the `[SignedIn(Caller.Staff)]` record the Host's sign-in mapping
  makes, granted them as a module grants (`request.ModuleGranted`), so a policy with the `_ when request.ModuleGranted => null`
  arm (the scaffold's) runs them for staff; refuse any of them in an arm above it. Open one to other callers with
  `o.BeyondStaff<TOperation>()`, which your policy then decides
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A Host that adds an external sign-in scheme declares external logins:** `auth.AddGoogle(...)` (any scheme with a
  display name) on a Host whose `host.Identity(o => ...)` doesn't declare `o.SignIn.ExternalLogins()` fails the build
  where it sees the scheme added (LEVEE280) and, added out of its sight, no longer starts, its message naming the scheme
  and the fix. Under 0.17 the scheme had no page to reach it, and every request it was asked for, under
  `dotnet levee dev` each one, failed on its unset options. Declare them, or take the scheme out
  ([External logins the app supplies](docs/sign-in.md#external-logins-the-app-supplies),
  [From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **`Identity:Issuer` is the issuer where `o.Issuer` isn't set:** a Host whose configuration sets it, and whose code
  didn't read it, now issues its tokens under it, as a Host that reads it already did; a web's provider address and
  every client's keep working where it's the Host's own public address. Leave `o.Issuer` set where the app sets it
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Levee.Identity's schema moves to version 2:** it keeps the approvals of destructive calls. Run the Tool (its
  `LeveeSchema.Modules`, then the runtime role's grants) before a 0.18 Host that composes Levee.Identity starts; until then
  the Host refuses to start, naming the module and the fix
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A founding is held to its caller's words:** `IMemberships.FoundParentAsync` now fails its operation with
  `access.beyond_issuer` where the caller's credential (a back-office client, an API key, a staff person's connection)
  doesn't hold every word the top role grants, or is bound to a scope key, as `GrantAsync(parent, ...)` and an invitation
  already were. A back office that founds organizations is issued the top role's words, or founds as staff signed in
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **No key or client is issued a `levee.` word** (`access.reserved`), in a scope's own write, by the platform, or adopted by
  the owner (`LeveeOwner.AdoptClientAsync` throws with its Fix): those are Levee's own administration's
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Owner steps before 0.18 Hosts:** `LeveeSchema.Upgrade` (the membership directory's functions), then
  `LeveeSchema.Modules(LeveeComposition.Modules)` (Levee.Invitations' schema 3, Levee.ApiAccess' 3: the directory's pending
  invitations, credentials named by the platform and their receipts), then the runtime role's grants. A Host composing a module
  older than its package refuses to start, with that Fix ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **`IMemberships`, `IApiKeys` and `IRegisteredClients` gained members** (`ParentsAsync`; `IssueAsync`, `RevokeAsync`,
  `ListAsync` naming a `CredentialTarget`), each with a default that throws with its Fix, so an app's own implementation keeps
  compiling; implement them where it's called ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Staff's admin over what runs needs the owner's three steps before 0.18 Hosts start:** the app's migration
  (`UpgradeLeveeSchema()`, which replaces the job-end functions so an end Oxbow decided waits on a staff retry),
  `LeveeSchema.Modules(LeveeComposition.Modules)` (inbound's schema 3, webhooks' 3, events' 2: each adds staff's
  functions, and a Host composing a module older than its package refuses to start, as it always has), then what
  `dotnet levee db grants <app_role> --jobs-role <jobs_role>` prints (the queue's staff functions; until it's run, the
  queue's admin operations are refused with that fix). Nothing an app wrote changes meaning. The app's runtime role now
  reaches staff's admin functions, each refusing any transaction but the platform's marked by Levee's admin operations
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A job enqueued from 0.18 keeps what it runs (`levee:operation`) and, where it declares a discard, the attempts its
  discard waits for (`levee:attempts`) in its metadata:** staff see a sealed job by name, and a retry that would only
  discard it is refused. A job queued earlier is shown and judged by what its envelope says; a sealed one's says nothing, so once Oxbow ended it staff don't run it again
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **To give staff the jobs and audit operations, reference `Levee.Admin` from the project that declares the app's
  context;** the inbound, webhooks and drains operations come with those modules wherever they're composed. Each is the
  platform's staff's alone (an app's policy keeps its veto in an arm above `_ when request.ModuleGranted => null`), and each
  change (a retry, a cancel, a replay) needs the app's approval of that very call (`IApprovals`, Levee.Identity's for staff)
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **A captured provider's key needn't be set in Development any more** ([a captured provider's key in development](docs/decisions/a-captured-providers-key-in-development.md)).
  Nothing an app wrote changes meaning; to stop asking a developer for a key Development never sends, split it out of the
  provider's settings record and send it from the registration. Before:
  `[Settings("AcmeMail")] internal sealed partial record AcmeMailSettings(Uri Url, [property: Secret] string Key);` with
  `.AddHttpMessageHandler<AcmeMailAuth>()` (a `DelegatingHandler` taking `AcmeMailSettings`). After:
  `[Settings("AcmeMail")] internal sealed record AcmeMailSettings(Uri Url);` beside
  `[Settings("AcmeMail", KeyOf = typeof(AcmeMailApi))] internal sealed partial record AcmeMailKey([property: Secret] string Key);`,
  registered `services.AddLeveeProvider<AcmeMailApi, AcmeMailSettings>(s => s.Url).AddLeveeKey(ProviderKey.Bearer<AcmeMailKey>(key => key.Key))`
  (`Header`, `Headers`, `Basic` or `Query` where the vendor reads it there), and the handler deleted. The key keeps its
  configuration key (`AcmeMail:Key`, `AcmeMail__Key`): a deployment sets nothing new. A client-credentials client kept
  as a key is `AddLeveeClientCredentials<AcmeSettings, AcmeClient>(s => s.TokenUrl, c => c.ClientId, c => c.Secret)`
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Development has no client-credentials token for a provider it answers itself** (a stand-in, `Off`, `Drop`, a
  delivery captured): no exchange is made, not even with Levee's former in-process token stand-in, and the provider's
  transport refuses every send. A stand-in never saw a credential, so no app code reads the difference
  ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Where a send may reach the vendor the key is asked for as the Host starts:** any environment but Development,
  `--real`, `--record` (placed on a request nothing was saved for, never on a replay), `Sandbox`, `Local`, `Real`, and a
  test that fakes the provider's wire (`AddLeveeVendorWire`), whose configuration now sets the key, as the Examples'
  tests set `AcmeMail:Key` ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).
- **Resumable subscriptions are opt-in and use the Host's shared key ring:** an `IResumableSubscriptionHandler`'s positions
  are sealed under Data Protection; a Host with none logs a warning with its `Fix:` and reads those streams whole, as
  every other subscription is read as it opens. A Host whose ring is its own reads a reader resuming from another replica
  whole too, and logs a warning with its `Fix:` the first time it's sent a position sealed under a key its ring doesn't hold. For a live page to resume, upgrade every Web replica before the Hosts
  serve a resumable subscription to it: a 0.17 Web replica sends a feed's opening items again on a reconnect, as it
  always has ([From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180)).

### Levee
- **An app composing no module of Levee's holds an owner's plan of no drain:** `LeveeOwnerPlan.Of` refused its
  registration as holding no composition, so the scaffold's Tool, with a Composition and no module, stopped at its
  first deploy; it now reads no drain and grants none.
- **Every sign-in Fix compiles:** the third-party issuer's Fix sets `o.Issuer = new Uri("https://<your-host>/<your-mount>/")`,
  where it assigned a string to a `Uri`, and a consents read outside the provider names `o.ThirdPartyClients()`, where it
  wrote a literal `...`. A test compiles every `builder.AddLeveeHost(host => host.Identity(...))` a Fix or a Shape writes
  against sign-in's real options.
- **Staff are the credential the request's authentication validated:** the Host's validation keeps, with the request and
  by the token it validated, what it took of a staff token (its subject and sign-in), before any claims transformation of
  the Host's. A result names its credential by carrying that token (its properties keep it), whatever becomes of its
  principal: changed in place, copied, replaced by the Host's transformation, or the result cloned and set as the
  request's. Levee's entry points run the app's mapping on the result they map, and the generated mapping makes the
  record of that result's credential alone (`LeveeStaffCredential.Validated`, refused by hand by LEVEE020). A user the
  Host sets since in the result's place, or a principal of another scheme mapped on the same request (a consent's
  session), is its own claims' caller. A policy's merge of several schemes' results is read of each scheme's own answer,
  never asked again of the authentication service, a scheme that forwards (Levee.Identity's, to OpenIddict's) followed:
  one that succeeded with a credential is that credential, and several that succeeded are no one, whatever identities
  each left. A request's credentials are its own while it runs: set on another request, or kept past it, they hold
  nothing; and work the app's mapping starts maps no one's credential once the mapping returns.
- **A member's write at its parent's level refused by a row's policy** is told by the store for the level it wrote at,
  its Fix the store's own (`migrationBuilder.EnableScopeParentWrites(...)`), never read back from a message's text.
- **The leads' Fix writes a migration's leads as literals**, `migrationBuilder.Sql(LeveeSchema.CredentialLeads(new
  CredentialLeads { ApiKeys = new("<your-lead>_") }))`: a migration reading the app's declaration would write, replayed
  later, what the declaration says then.
- **A member writes their organization's own rows at its level**, held to their role there: an operation at
  `Level = ScopeLevel.Parent` naming the organization saves, flushes and writes by SQL to its tables opened with
  `EnableScopeParentWrites`, only the rows of the organization their membership pins. LEVEE124 still refuses a write whose
  input names no parent (a caller held to the organization by its credentials reads there), a vendor's action, a stream and
  `[Cached]`; signals, sends, jobs and processes stay refused at that level, and an invitee's acceptance joins and saves
  nothing.
- **`ProductEvent.Parent`**: the organization a member's write at its level committed under, as the database pinned it;
  null on every other event, an observed one's included.
- **A member's write at its parent's level refused by a row's policy** (a project moved to another organization, a row
  written to a table not opened to its members) answers `scope.violation` with the fix, as one the parents' trigger
  refuses does.
- **`LeveeOwnerPlan`:** what the owner grants for the modules an app composes, read from the registration its Hosts compose with
  (`LeveeOwnerPlan.Of(services)`): each drain's login.
- **A module's sender** runs the operations its module declared for it alone, granted them as a module grants.
- **A module's operations ([A module's operations](docs/modules.md#a-modules-operations)):** a module of Levee's own contributes
  operations to the catalog of a root that composes it and of none that doesn't, their contracts a package of the Contracts role
  a client or a web references alone, their handlers the module's, refused at start where the handler the container resolves
  isn't the module's. Each is the platform's staff's alone (`access.staff_only`), the app's policy keeping its veto, and
  `o.BeyondStaff<TOperation>()` opens one; `GET /ops` and MCP list them to staff alone whatever the policy answers of listing.
- **A destructive operation is approved call by call:** `[Operation(..., Destructive = true)]` runs only once a person approved
  that very call (its operation, its whole input, its caller) through the approval the app composes, spent in the call's own
  transaction; refused `approval.required` with the receipt otherwise. It's a write that runs again harmlessly, keeps no answer
  under an idempotency key, carries no `[Secret]` and is never enqueued.
- **Two operations sharing a name or an MCP tool's name** are refused as the catalog is made, naming the type, assembly and
  module of each.
- **`Caller.StaffDelegate`, `IStaffDelegatePrincipal` and `Consent.Staff`** name a client the platform's staff connect,
  which arrives in 0.18.1: nothing in 0.18.0 makes one
  ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).
- **Staff administer organizations, their members and credentials through Levee's own operations**
  ([admin](docs/admin.md), [decision](docs/decisions/staff-administer-organizations-and-credentials-through-levees-own-operations.md)):
  `levee.orgs.*` and `levee.members.*` (Levee.Organizations), `levee.invitations.*` (Levee.Invitations), `levee.keys.*` and
  `levee.clients.*` (Levee.ApiAccess), the staff's alone, from the Host, a read's word
  (`levee.<set>.read`) apart from a write's; grants and revocations approved call by call.
- **The membership directory:** `IMemberships.ParentsAsync(after, limit)` lists every organization with a member, a project
  under it or a pending invitation, a page at a time by key, from a platform operation.
- **Credentials named by the platform:** `IApiKeys` and `IRegisteredClients` issue, list and revoke at a `CredentialTarget`
  (a scope key whole, a holder in one, an organization for a client) from a platform write, held to the caller's words.
- **Staff administer what runs, through `/ops`, the client and MCP:** `levee.jobs.list`, `.inspect`, `.retry`, `.cancel`;
  `levee.inbound.list`, `.replay`; `levee.webhooks.list`, `.replay`; `levee.audit.query`; `levee.events.drains`,
  `.rejected`, `.replay` — the platform's staff's alone, read under `levee.<set>.read` and changed under
  `levee.<set>.write`, each change a call a person approves. Every tenant's jobs by what they run, who enqueued them and
  how each attempt ended (never their arguments or an error's words), one retried or cancelled as the very execution staff
  saw; a vendor's deliveries with their binding, replayed by their source within its window; a tenant's outbound
  deliveries by their endpoint's origin, replayed named with their tenant; the audit one scope's, parent's or the
  platform's records a window and a page at a time, with the events each tracked; each drain's place, what it rejected
  and a rejection asked again. A retried job or a replayed delivery runs as whoever enqueued or sent it, never as staff.
- **`[Settings(..., KeyOf = typeof(TheProvider))]`:** a provider's key record, under the provider's section; the
  container refuses it to anything that takes it, and the start asks for it only where its provider's sends may reach the
  vendor. A start refused for an unset secret, where Development answers a provider itself, says how to split its key out.
- **Every Fix and guide shape composes a Host side as the build lets it:** a message or a needs entry that told a Host to
  write `AddLeveeIdentity(configuration, environment, o => ...)`, `.AddGoogle()` on what it answered, or
  `MapLeveeIdentity()` (which LEVEE196 refuses) now writes `builder.AddLeveeHost(host => host.Identity(o => ...,
  auth => auth.AddGoogle(...)))` and `app.MapLeveeHost()`; messages name sign-in as the Host's, not by the call. A test
  holds every Fix and shape to it.
- **A subscription can resume where its reader was:** a handler that's an `IResumableSubscriptionHandler<TSubscription,
  TItem>` yields what is, read in one read-only operation with its feed's position, then `Resumable.At(position)`, then
  each change and the position past it; `ResumeAsync` answers the changes past a position, or null where its feed no
  longer keeps it, and a replay that finds a gap yields `Resumable.Reset`. Positions are sealed for the reader and bound
  to the stream's caller, scope, the caller's roles there and its input, for `LeveeOptions.SubscriptionResume` (an
  hour); a resumable stream whose caller now reads as another role ends with `stream.view_changed`
  ([Resuming a stream](docs/subscriptions.md#resuming-a-stream)).
- **The 0.18 upgrade says what holds:** only a destructive change of staff's administration is approved call by call
  (founding an organization and inviting a member run as sent; a key or a client asked for is a receipt whose secret staff
  take on the Host's page); a delivery's handler sends another operation as the platform through an interface a
  Composition class implements, never by making the principal itself (LEVEE021); and a policy under Levee's name that's
  exactly an installer's is moved by the read-once migration like Levee's own.
- **Every Fix and Shape's code compiles as written:** where a message told the app to declare staff or its roles with
  `AddLevee(o => ...)`, which takes the catalog the generated registration passes, it now writes the registration the app
  calls, `services.AddLeveeOperations(configuration, o => o.Staff())` (and `o.Membership(...)`); the credential leads'
  owner step names `LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads)` where it wrote `(...)`; a drain's role is made
  with `LeveeSchema.Roles(<yourAppRole>, <yourJobsRole>, "<drain>")` where it wrote `...`; and a webhook's Shape names the
  app's source, `o.Webhook<YourSource>(...)`, where it wrote `TSource`. A test compiles every `AddLeveeHost`,
  `MapLeveeHost`, `AddLeveeOperations`, `AddLevee`, `LeveeSchema.*` and `LeveePostgresOptions` a Fix or Shape writes
  against Levee's real types and generated Host composition.
- **A plan of no drain never takes the place of the app's:** `AddLevee` registers its empty `LeveeOwnerPlan` only where no
  composition registered one, and a composition's replaces it, so a registration that calls `AddLevee` after the generated
  `AddLeveeOperations` no longer reads as declaring no drain, which a Tool's `LeveeSchema.Drains` would have taken back.
- **The audit shows a client's id as long as it always has:** an app's own delegate names its client without the identity
  provider's bound, so `levee.audit.query` reads back a readable id of up to 200 characters, as before 0.18; the provider
  still takes one of at most 100.
- **`IConsents` asked from a credential's call refuses the call:** a delegate's, a key's or a client's call reaching
  `IConsents` answers `access.not_granted` (403) with the check's message and its Fix, the whole call refused whatever
  its handler makes of it, where it answered 500 `internal`; in a process that serves no third-party clients too, before
  it's told where consents are served.
- **A token of any kind but a delegate's that names a client (`levee_client`) is no one's** in the generated mapping.
- **Internal documentation only:** the staff connection standing port says that what it reads stays held until the asking
  call ends. No behaviour change.

### Levee.Admin
- **New: staff's admin over what runs, a module of Levee's own** (jobs and the audit), composed by referencing it from the
  project that declares the app's context; a Host without Levee's jobs or its store answers its operations with the fix. Inbound
  deliveries', webhooks' and drains' admin come with their own modules. Its contracts are `Levee.Admin.Contracts`, which a
  client or a web references alone.

### Levee.Admin.Contracts
- **New package:** the contracts of Levee's own administration, which a client or a web references alone.

### Levee.ApiAccess
- **A credential asked for through an AI's client is a receipt:** `levee.keys.issue` and `levee.clients.issue` make nothing and
  answer no secret; the staff person who asked takes the credential on the Host's own page within 15 minutes, and only then is
  it made. A repeat of the same request answers the same receipt; reused for anything else, `idempotency.mismatch`.

### Levee.AspNetCore
- **A consent mapped by one call:** `MapLeveeConsent[<TPage>](path, begin, callback, finish, scheme, caller)` maps the
  form's page, its begin and the callback, returning a `LeveeConsentBuilder` whose `.Form[<TPage>](path, begin)` adds
  another form on the same callback; a convention on it holds for every endpoint it maps. The page's token is minted for
  the session the scheme reads, never a principal an app's group or fallback policy merged in; the begin is checked for
  that session before anything is bound; a browser from another site takes one same-site step so its antiforgery cookie
  is never replaced. Refused as it maps or starts: a begin returning no `IOperation<OAuthConsentRequest>`, an app's page
  without Razor components, no antiforgery, a callback that isn't one literal path of its own.
- **A resumable subscription's stream resumes from `Last-Event-ID`:** it answers `Levee-Resumes: 1`, sends each position
  as a `position` event whose id the reader sends back, and says first `resumed` or `reset` (a position that's another
  stream's, tampered with, expired, or no longer kept), on any replica sharing the key ring.
- **A Host whose key ring isn't its replicas' says so:** the first time a Host is sent a resumable stream's position
  sealed under a key its Data Protection ring doesn't hold, as a replica keeping a ring of its own seals it, it logs a
  warning with its `Fix:` (one key ring every replica shares), once; the stream is read whole, as a reset, as before. A
  position altered or expired under a key of the Host's own ring, the one it seals with or one its key manager keeps from
  before a rotation, logs nothing; rings that give every key one id (an ephemeral provider's) can't be told apart and are
  never warned of.
- **`ResumeSealedElsewhere` is said only of a key the Host's ring doesn't hold:** a position expired or altered under a key
  the ring rotated from and still keeps (its key manager's) is a reset with no warning, as one under the key it seals with
  is.
- **A subscription stream the Host stops as it writes its first event is answered `503`,** as one still opening is, and
  one it stops mid-write ends quietly: the server logged an unhandled `OperationCanceledException` from its writer.

### Levee.Cli
- **`dotnet levee diff` on an app's access word beginning `levee.` renamed** (LEVEE261) fixes it by granting the new word
  as the old was, never by keeping the old, which no build accepts.
- **`dotnet levee new --composition`**'s Tool calls the Composition's registration to read the drains it declares, and grants each
  declared drain's role.
- **`dotnet levee dev`** grants the drains only as the Tool does and takes none back, and holds a kept database's other drain
  roles to the Hosts' unless the Tool's `LeveeSchema.Drains` recorded them as declared, which takes back a role the app no
  longer declares itself. What the Tool granted is read from the database its run left, never from the Tool's source.
- **`catalog`, `diff` and `check`** read a module's operations from the Host's build as handled by its package, marked as the
  module's and as approved; `diff` names a change to either.
- **`dotnet levee generate adapter`** scaffolds the address record, the provider's key record and `AddLeveeKey` in place
  of a key handler.
- **`dotnet levee dev` holds a kept database's drain roles to the Hosts' once the Tool ran.** A database 0.17.2 granted
  another drain's role, with no record of the drains the app declares, was refused before the Tool ran, with a reset as its
  fix, though the Tool's first `LeveeSchema.Drains` run adopts and takes back that role. Dev now runs the Tool first, and
  refuses only a role still reading the audit as a drain once it has, naming `LeveeSchema.Drains` as the fix.
- **`dotnet levee dev` reads what the Tool granted as drains from the database its run left:** never from the Tool's
  source, where an alias, a helper or a comment misread it. Dev grants and takes back no drain; a role the Tool's
  `LeveeSchema.Drains` recorded as declared is the Tool's to take back, and any other reading the audit is held to the
  one the Hosts name.
- **The scaffold's pipeline fixture reads its plan over the Host's own settings:** Development, the Host's appsettings and
  user secrets and the environment, as the Host under test reads them, where it read an empty configuration.
- **`dotnet levee dev` evaluates a solution's test projects a few at a time:** each test project it may leave out of its
  first build is evaluated by a `dotnet msbuild` of its own, now at most as many at once as the machine has processors,
  where a solution of many test projects started them all together.
- **`dotnet levee dev --help` says which configuration a test project is evaluated under:** the one the solution's build
  gives it, from the solution configuration the environment's `Configuration` and `Platform` name (else MSBuild's
  default), as a `.sln` maps it or a `.slnx` leaves it unmapped; one whose configuration can't be read is built.

### Levee.Client
- **`LeveeClient.ResumeAsync(subscription, after, ct)`** reads a stream in order as `ResumableEvent`s: `Reset` (every
  fresh open) or `Resumed`, its items, and each `Position` to resume from.

### Levee.EntityFrameworkCore
- **`EnableScopeParentWrites(table, column)` / `LeveeSchema.ParentWrites`**: a parent's table its members write at its
  level, and the platform; `dotnet levee db isolate <table> <column> --parent --members-write` prints it. The audit's
  aggregates and parts keep the organization a write at its level changed, from the pin, and its members read its history
  there (`IAggregateHistory`); no project and no caller held to it by credentials does.
- **A project's write that hands a rename of its own project's row to the platform commits:** the parent mapping is
  taken only where a statement changes a project's key or organization, so a rename no longer waits 5 s on the project's
  own write and fails as `contention`. Making, moving or removing a project is refused to anything but the platform's write
  (`scope.violation`, with the fix), a cascade from a member's write included.
- **Each of Levee's calls in a policy is read once a statement:** every installer (`EnableScopeIsolation`,
  `EnableScopePartitionIsolation`, `EnableDeclaredIsolation`, `EnableScopePartitionReadOnly`, `EnableScopeParentIsolation`,
  `ShareAcrossScopes`, `EnablePlatformOnly`, `EnableScopeHolderIsolation`, and `dotnet levee db isolate`, `share`,
  `platform`), and Levee's own records' policies, put each call in a scalar subquery Postgres evaluates once a statement:
  a count of one tenant's 100,000 rows took about a third of the time it did, and one the policy alone narrows about a
  quarter ([the decision](docs/decisions/the-scope-policy-read-once-a-statement.md)).
- **A row refused by row-level security is `scope.violation` whatever language the server speaks:** told by the routine
  Postgres names (`ExecWithCheckOptions`), never the message's English text, so a server whose `lc_messages` isn't English
  answers a write outside its scope as one, and a ledger's refusal of another scope's key with it. An EXECUTE never
  granted, or a refusal of Levee's own functions, stays the deployment's unclassified error.
- **The ledgers' keys are filled once a row:** an upgrade from 0.17.0 or 0.17.1 computes each idempotency key's and once
  marker's keys by their triggers alone, where it computed each twice.
- **A session with `standard_conforming_strings` off** reads Levee's SQL as one with it on: a founding's probe takes a
  partition holding `_`, `%` or `\` as written, and the start's and the grants' reach of the runtime role hold a schema
  named `pgx` as any other, where a plain literal's backslash had been eaten.
- **`LeveeSchema.Drains(roles)`:** every declared drain's role granted, and what a drain's grants gave a role no drain names any
  longer taken back, nothing else of it touched; a database an earlier release granted read for its drains the first time.
- **Staff's audit query reads a client as the provider takes one:** a metadata document's URL with a path in any script is
  projected, where only ASCII was; an id that reads other than it's written is read as none.
- **Staff's audit query names an MCP client by its metadata document's URL** as the audit recorded it.
- **A signal listener whose connection sets `KeepAlive` stops within a second too:** it waited on Npgsql's keepalive-bounded
  wait, so a stop that wait missed held the Host for up to the keepalive interval. It now waits a second at a time like
  any listener and keeps its connection alive itself at the `KeepAlive` interval, still hearing what commits meanwhile.

### Levee.Events
- **A drain's start checks name the Tool's 0.18 grant:** a drain's role lacking its grants, or shared with another of
  the app's connections, is refused with `LeveeSchema.Drains(<YourDrainRoles>)` from `LeveeOwnerPlan`'s drain logins as
  the fix (`LeveeSchema.DrainGrants` for a drain kept on a connection string), and in a pipeline test
  `LeveePostgresOptions.Plan`.
- **The docs name the Tool's 0.18 grant for drains:** the events and Postgres guides said the Tool grants a drain's role
  with `LeveeSchema.DrainGrants(drain)`; they now give `LeveeSchema.Drains(roles)` from the drains the app declares
  (`LeveeOwnerPlan.Of(registered).DrainLogins`), with `DrainGrants` kept for a drain granted by hand.
- **`DrainOptions.Login`:** a drain's role by its login, its data source made as every login's is, and what the Tool grants.

### Levee.Http
- **`AddLeveeKey(ProviderKey)`:** the provider's own key, `ProviderKey.Bearer`, `Header`, `Headers`, `Basic` or `Query`
  over members of its key record, read by Levee from the record's bound values and put on each attempt that reaches the
  vendor, to the registration's own address, after every handler, and taken off again; a send with its own credential
  carries that instead, and one already carrying the key's header is refused.
- **`AddLeveeClientCredentials<TSettings, TKey>(tokenEndpoint, clientId, secret)`:** a client kept as the provider's key,
  read only as an exchange starts; its token endpoint's client takes no handler of the app's.
- **A provider Development answers itself is never connected:** its transport refuses whatever would reach it.

### Levee.Identity
- **The approvals' table and functions** in the module's schema, reached by the runtime role through Levee's functions alone.
- **`levee_staff_hold(uuid, text)`:** what an approval's spend and a credential's redemption hold the staff grant by, in the
  identity module's schema 2 (unreleased, amended: a database a 0.18 preview Tool installed runs the Tool again).

### Levee.Identity.Host
- **ASP.NET Core's own authentication service:** the Host's sign-in doesn't replace `IAuthenticationService`, so its
  metrics stay and a Host may run a service of its own.
- **`t.Staff()` and `.LeveeStaffAccess(...)` refuse the Host's start** until staff connections through third-party
  clients arrive, in 0.18.1; nothing in 0.18.0 issues a staff delegate's token.
- **`Identity:Issuer` read where `o.Issuer` isn't set**, so taking third-party clients is `o.ThirdPartyClients()` and the
  setting ([Third-party clients](docs/sign-in.md#third-party-clients)).
- **A client's permissions follow its resource's words:** a third-party client kept before a resource offered a word is
  let ask for it, as one made since is.
- **Staff approve the destructive calls they ask for:** where the Host composes sign-in and the platform's staff, an
  operation declared `Destructive = true` is approved on the provider's Approvals page (`o.Paths.Pages.Approvals`,
  `o.Pages.Approvals<T>()`): the refused call kept for the staff member who asked, shown to and approved by them alone,
  freshly signed in, their account able to sign in, under a live grant, and spent once by that very call in its own
  transaction, the grant held to its commit; a caller no one approves for is refused with no receipt
  ([A destructive call staff approve](docs/sign-in.md#a-destructive-call-staff-approve)).
- **Staff take the credentials they ask for:** the provider's Credentials page (`o.Paths.Pages.Credentials`,
  `o.Pages.Credentials<T>()`) lists the API keys and registered clients a staff member asked for (`levee.keys.issue`,
  `levee.clients.issue`), and takes one, its secret shown once on that answer and never to the caller, or declines it:
  for them alone, freshly signed in under a live grant; a receipt answers that page alone, never an in-process call as
  another staff principal
  ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).
- **What a token is held to is read once, as it's validated:** a stream's recheck, introspection and a code's or refresh
  token's redemption hold the token to what was read of it then, so a claims transformation changing the request's claims
  in place changes nothing of what an open stream is held to.
- **A staff member lands on the staff pages from any fresh sign-in:** the Approvals and Credentials pages match their person
  to the platform's grant by the addresses the Host verifies for them, as any sign-in does, so one whose grant was never
  matched is no longer sent back to sign in again and again.
- **A destructive call is kept for approval only for staff the Approvals page serves:** where the app recognizes its staff
  itself and keeps no platform staff (no `o.Staff()`), or no live grant holds the caller, the call is refused naming no
  receipt and nothing is kept, where an approval no one could give was kept before.
- **A metadata document's client id is one a person reads as written:** an id holding a control, format, space, private or
  unassigned character is refused before its document is fetched.
- **A code or refresh token is redeemed as the provider validated it:** the token endpoint, and a device's approval page,
  read the token or user code OpenIddict validated, copied before the request reaches them, never through authentication,
  whose claims transformation is the app's. A connection's or a member's consent issues the words it keeps at most, read
  from the consent as stored: a word the Host's transformation added to a code was issued before.
- **The staff pages act for the cookie's own person:** the Approvals and Credentials pages take the account and its stamp
  from the provider's cookie as the browser presented it, with its freshness, never from the principal the Host's claims
  transformation returns, which could name another staff member.
- **A credential staff asked for is taken under their grant held:** the staff grant is held in the credential's own
  transaction to its commit (`levee_staff_hold`), as an approval's spend holds it: a revocation of the grant commits
  before the credential is read, which then takes nothing, or after its write, never between.
- **Every provider action acts for the account the browser's cookie presented:** authorizing a client, approving a
  device, answering a consent, the connected apps page, staff's pages, the account's own pages, signing out, and
  `MapLeveeConsent`'s session (`Levee.Identity.Session`) read the account from the provider's cookie as the cookie
  handler read it, before the Host's claims transformation. A transformation returning another account's whole principal,
  its stamp still valid, got a web's token, a device, or another account's consents as that account before.

### Levee.Invitations
- **The organization's delivery Fix compiles as written**, its partition's `Deliver` spelled out beside it.
- **`Deliver` without `DeliverToParents`**, beside the staff's invite to an organization, refuses the start; an
  organization's invitation made where it's declared alone is refused, never written undelivered.

### Levee.Mcp
- **A module's staff operations:** an in-process server lists them to staff alone and projects one only where the Host's own
  catalog holds it; a server sending over the wire (`Send`) projects none.

### Levee.Organizations
- **New package:** the platform's directory, composed by one reference; `IParentFounding` makes the app's own organization row in
  the founding's transaction.

### Levee.Pages
- **`ConsentFormState`:** the state of a consent's form page, `Connect` (the form) or `Continue` (its same-site step).

### Levee.Testing
- **`LeveePostgres` makes and grants only the drains the app declares:** `Plan`'s drain logins, or the role `DrainRole`
  names by hand; a module a drain reads, composed alone, makes no role and grants nothing, as the Tool and
  `dotnet levee dev` grant. The scaffold's pipeline fixture, with a Composition, reads its `Plan` from the Composition's
  registration as its Tool does.
- **`LeveePostgresOptions.Plan`:** the drains' roles made and granted from the app's owner plan, as its Tool grants them.
- **`LeveeHostPlan.Of<TEntry>(register)`: a pipeline test's drains read over its Host's own settings.** The app's
  Composition registration, run over the settings a `WebApplicationFactory<TEntry>` Host reads in Development (its
  appsettings, user secrets and environment, `ASPNETCORE_`-prefixed variables among them), so a drain the Host's settings
  select is the one the fixture's database grants (`LeveePostgresOptions.Plan`). `dotnet levee new`'s fixture uses it; one
  that built its plan over `Host.CreateApplicationBuilder` missed a setting only a web Host reads.

### Levee.Web
- **A consent mapped by one call:** `MapLeveeConsent<TPage>(path, begin, callback, finish)`, as a Host's, the page's form
  for the signed-in session (its `GET` requires sign-in), its begin 401 for no one signed in before its token is read.
- **A live page's resumable stream resumes on reconnect:** each run up to a position is one `levee/run` event the browser
  takes whole; reopened, a feed adds only what came since rather than its opening items again, and a reset loads a feed's
  page again ([Live pages](docs/web.md#live-pages)).
- **A refused consent says why in Development:** `ConsentRefusedState.Reason` is the operation's refusal, its code and
  message (`scope.member: …`), in Development alone, and the plain-text answer carries it there too; in any other
  environment it's null and nothing the operation said is shown, as before. Levee.AspNetCore's Host-side consent alike.
- **A page the platform refuses again right after it reloaded isn't reloaded again:** a fragment refused as no one for a
  signed-in browser reloads the page, so the session's own sign-in can refresh or end it; one refused again within
  seconds of that reload (a platform that trusts another issuer or audience than the web's tokens carry) reloaded without
  end, where it's now shown as any failure and logged with its `Fix:`.
- **A sign-in leaves no correlation or nonce cookie behind:** a challenge the web answers itself (the sign-in's same-site
  step, the page to try again, a guest given back) kept the pair OpenID Connect's handler had already set for it, one
  pair per sign-in until it expired; it now sets none, and another tab's sign-in still at the provider keeps its own.
- **A live page's stream opening as the web stops is answered `503`** (`operation.cancelled`), where it threw out of the
  endpoint into the server's log.

### Levee.Analyzers
- **LEVEE253, a consent's form, begin and callback are mapped by one call:** a call to the removed `LeveeConsent.Begin`
  or callback-only `MapLeveeConsent` names the one call; LEVEE250's and LEVEE252's fixes name it too.
- **LEVEE280 refuses only a scheme the start would:** a scheme is offered by its display name, one definition the build and
  the start share, so an external scheme registered with a null or empty display name no longer fails the build, and one
  whose display name is read as the app runs is left to the start. Its Fix moves the registration as written, the scheme's
  name and display name kept (`auth => auth.AddOAuth("acme", <YourConfigureOptions>)`), where it dropped them.
- **LEVEE253 binds the removed consent calls' arguments as the compiler does:** by name in any order as well as by
  position, the extension's static call's endpoints too (`MapLeveeConsent(endpoints: app, callback: ..., finish: ...)`),
  where a named first argument went unnamed.
- **LEVEE211, a test's database that installs the app's modules says which drains it grants:** where Levee.Events is
  referenced, `new LeveePostgresOptions { Modules = ... }` without `Plan` or `DrainRole` fails the build, naming each:
  `Plan = LeveeOwnerPlan.Of(<YourRegisteredServices>)`, `DrainRole = "<yourDrainRole>"`, or `DrainRole = null` where no
  Host under test runs a drain.
- **LEVEE212:** a composition declaring a partition's invitation delivery and no organization's, where Levee.Invitations
  serves the staff's invite to an organization, fails the build; one configured in a helper or a method group is the
  start's to refuse.
- **LEVEE211 reads options where it sees them made:** a `with` on options a `new` or a field or property of the project's
  own makes is judged with what it changes (`Migrated with { Modules = ... }` without a drain said fails; options kept only
  to be changed by a `with` are judged as each of those), and a list of no modules (`Modules = []`) installs none.
- **LEVEE280 judges only ASP.NET Core's own registrations** (`AddGoogle`, `AddOpenIdConnect`, `AddOAuth`,
  `AddRemoteScheme` and their like): a helper of the app's or a vendor's taking a remote handler's options may add no
  scheme, so it's the start's to judge.
- **LEVEE253 holds a static call to the package its class names:** where Levee.Web and Levee.AspNetCore are both
  referenced, `Levee.AspNetCore.LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, ..., "<scheme>", <mapper>)`
  is the Host's removed call. Its Fix gives a Host both shapes: its own form page, `MapLeveeConsent<YourFormPage>(...)`,
  or, where it has none, Levee's plain one, `MapLeveeConsent(...)`.
- **LEVEE196 tells a side called by hand once:** a Host calling a side's own activation or mapping as 0.17 did is told
  by the Fix that names the generated call in its place, not also that the side isn't activated or mapped.
- **The generated `AddLeveeHost` registers authentication and authorization**, which `MapLeveeHost` runs after, so a Host
  serving a Host side that brings no scheme (Levee.Inbound's alone) starts as LEVEE196's Fix writes it.
- **LEVEE253's Fix is the one call as the project's package takes it:** a web's, or a Host's with Levee.Identity's session
  scheme and mapper where it serves Levee.Identity, else its own cookie's; each, where a project references both.
- **Generated `AddLeveeHost` and `MapLeveeHost`** in a Host that references a module's Host side; **LEVEE196** holds a Host to
  them and refuses a side's own `Add…`/`Map…` beside them.
- **LEVEE260:** a destructive operation is a write run again harmlessly, with no `[Secret]` in its input.
- **LEVEE261:** an app's operation or word may not begin `levee.`; a module's must, its MCP tool's name within 64 characters.
- **LEVEE103** holds MCP tool names too, and a module's operations are composed only where their module is, handled by its
  package alone; composing one adds nothing to what LEVEE127 asks of the app's tests.
- **LEVEE044 and LEVEE180 know the staff delegate's record**, for 0.18.1's staff connections.
- **LEVEE004 refuses SQL that sets `levee.admin` or calls staff's admin functions (`levee_*admin_*`)**, at any table
  prefix: Levee's admin operations' alone.
- **LEVEE270, a provider's key is read by its registration alone:** a constructor's parameter or a service lookup of a
  `KeyOf` record. LEVEE120 lets a `KeyOf` record share its provider's section, no key both records'.
- **LEVEE280, a Host that adds an external sign-in scheme declares external logins:** a scheme whose options are a remote
  handler's (`AddGoogle`, `AddOpenIdConnect`, `AddOAuth`, any `AddRemoteScheme`), added on sign-in's authentication or the
  Host's own, where the Host's sign-in declares no `o.SignIn.ExternalLogins()`, fails the build with where to declare them;
  the start still refuses one added only as the app runs.
- **LEVEE253 names the removed consent calls however they're spelled:** `Levee.Web.LeveeConsent.Begin(...)`,
  `global::Levee.AspNetCore.LeveeConsent.Begin(...)`, an alias of the removed type, and the extension's static call
  `LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(app, ...)`, where only the bare call was named.
- **An `IResumableSubscriptionHandler` is a subscription's handler:** registered as one, and counted by LEVEE101 and
  LEVEE102 as a subscription's handler is.
- **LEVEE180 says what the Host's start says of `t.Staff()`:** while staff connections through third-party clients are
  still to arrive, a Host taking them is refused at build with the start's own Fix (take `t.Staff()` out, keep staff on
  their own sign-in), not told to add a staff delegate's record it couldn't use.
- **One release named for staff connections:** the start's refusals and every doc say they arrive in 0.18.1, and the
  sign-in decision example answers a client granted staff connect as a member until then.

### Docs
- **[A user's consent](docs/connections.md#a-users-consent):** the browser's side as one call, the form's page, its
  same-site step, the begin's checks, more forms on one callback, and a Host part handing on the Host's page.
- **What Levee defends against** ([security](docs/security.md#what-levee-defends-against)): the Host's own authentication
  pipeline (its claims transformations, an authentication service it decorates or replaces, results it copies or
  replaces) is trusted; what Levee holds whatever it does, and the four paths 0.18.1 reads past it
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)).
- **The roadmap's 0.18.1:** staff through any MCP client, and those four paths
  ([the decision](docs/decisions/staff-through-any-mcp-client.md), open).
- Security's "An organization's own rows"; the decision "An operation held to a parent" built; LEVEE124 rewritten.
- **[Postgres](docs/postgres.md#setup-as-the-owner):** each of Levee's calls read once a statement, and what the upgrade moves.
- **[Aggregates](docs/aggregates.md):** a child's policies compared with its root's as Postgres stores them.
- Admin says what founding an organization and inviting to one need, and that an organization's invitation is
  delivered through `DeliverToParents`; the Examples declare it.
- Deploying's upgrade to 0.18.0 says exactly what a 0.17.0 Host does on a moved database, and the consent's refusal page
  the start requires.
- [A module of Levee's own](docs/modules.md#a-module-of-levees-own), LEVEE196, and
  [the decision](docs/decisions/a-module-composed-by-its-references.md), built.
- **[A module's operations](docs/modules.md#a-modules-operations)**, LEVEE260 and LEVEE261, and
  [the decision](docs/decisions/a-modules-operations-the-platforms-staffs.md).
- **The decision [third-party clients taken with fewer pieces](docs/decisions/third-party-clients-with-fewer-pieces.md),
  built.**
- Jobs, inbound, webhooks, events and security say what staff reach, and how it's held.
- **[Vendor calls](docs/providers.md#its-settings)** and **[Inbox](docs/dev.md#inbox):** the provider's key as a record
  of its own, what Development asks for and what it never does.
- Admin, sign-in and the 0.18 upgrade say what inviting to an organization needs: every word of the role it invites (a
  member's to invite a member, the top role's to invite an owner); founding needs every word of the top role.
- **[From 0.17.2 to 0.18.0](docs/deploying.md#from-0172-to-0180):** the upgrade in the order an operator runs it: every
  reader on 0.17.2 first, what the build and the start ask of the app, the release's migration and the Tool's module
  versions, the Hosts, a table opened to an organization's members in a deploy of its own, and what changes at run time.
- **The roadmap's 0.18.0 section** leaves for its decisions, each built.

### Repository
- **A `src` project declaring a role** (`<LeveeRole>Contracts</LeveeRole>`) is built with the generator and the rules, as a
  module's contracts package is; the Tally fixture contributes `levee.tally.count_in` and the destructive `levee.tally.forget`.
- **Three tests no longer fail by timing:** the CLI's two suites whose apps build Levee's own projects run one at a time,
  after the shared pack; the polled children's tests hold the Host's own polls while they drive theirs; the examples'
  daily waitlist quota is tested inside one day's window, not across midnight UTC (and every quota-window wait floors
  the clock as the quota does). `shards.py` records why it compares shards by method.
