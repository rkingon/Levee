# Changelog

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
