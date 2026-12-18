# Changelog

## 0.18.2 (2026-12-18)

A fix release on 0.18.1, with no schema change: a third-party client's consent form that another tab's sign-in outdated goes back to its page with a fresh token, nothing granted, instead of refusing the client, as Device and Password already did. Deploying's upgrade sections read newest first, held by a test, and a flaky example test is fixed at its cause: an organization's invitation mail is answered before the next test reads the shared wire ([From 0.18.1 to 0.18.2](docs/deploying.md#from-0181-to-0182)).

### Levee.Identity.Host
- **A consent form another tab's sign-in outdated is its page again:** a third-party client's consent answered after the
  same account signed in again elsewhere goes back to the consent page with `?expired=1` and a fresh token, nothing
  granted, as Device and Password do, in place of `access_denied` "That consent isn't one waiting for your answer." for
  a consent that still was. Another account's answer is still refused to the client, and staff whose sign-in changed
  still sign in again for the connection ([Sign-in](docs/sign-in.md#the-pages)).

### Docs
- **[Deploying](docs/deploying.md#upgrading):** each release's upgrade section is in order, the newest first; "From 0.18.0
  to 0.18.1" sat after "From 0.14 to 0.15".

### Repository
- **Examples.Tests:** an organization's invitation a test sends answers its email and waits for it, as a tenant's does. Left to
  its job, the send went unanswered and its retries took the answer the next test on the shared wire had queued
  (`DigestMailTests` and `DigestResumeTests` failing at random).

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
