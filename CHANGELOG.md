# Changelog

## 0.21.0 (2026-12-23)

One consent across a vendor's several hosts, a consent the app confirms, and a person's consent for a holder. A provider
for each of a vendor's hosts (Google's Gmail, Docs, People) sends the one grant its owner keeps
(`AddLeveeGrantOf<TOwner>()`): one consent, one refresh, one generation, each host held to its own origin. A consent can
wait for the app's decision (`FinishPendingAsync`): its tokens are kept beside the consent that stands and sent by nothing
but one read of who consented for each action marked so, until `ConfirmAsync` makes it the one sent, in the app's own
write, or `RejectAsync` forgets it. And a signed-in person holding no holder consents for an agent's grant
(`Holders.Consent`), held to their sign-in and access word and doing nothing else of the agent's, so an agent with no
browser is connected to its own account at a vendor while manage ≠ use holds. Levee's schema gains columns and functions
beside what 0.20 reads: a 0.20.1 Host runs beside 0.21 ones on the upgraded database; the order is
[From 0.20.1 to 0.21.0](docs/deploying.md#from-0201-to-0210).

**Upgrading:**

- **Levee's schema stages consents and binds a holder's:** upgrade it (`migrationBuilder.UpgradeLeveeSchema()`) and run its
  grants again, as every deploy does. 0.20's writers of an attempt and of a consent's end are kept as wrappers for this
  release, so a 0.20 Host still rolling finishes the consents it began; roll every Host to 0.21 before mapping a person's
  consent for a holder ([the decision](docs/decisions/a-person-consents-for-a-holders-grant.md)).

### Levee
- **`ConsentGeneration`:** which consent of a grant stands (`Value`), of that very grant; kept as its text (`ToString`,
  `ConsentGeneration.Parse`) ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms)).
- **`PendingConsent`:** a consent exchanged and waiting for the app's decision: its row (`Connection`), the generation it
  becomes (`Generation`) and the scopes the vendor granted (`Scopes`); carried through an Application port.
- **`Holders.Consent`:** a signed-in person holding no holder consents for the holder its `IHeldOperation` input names, and
  does nothing else of the holder's; shown in the catalog, breaking to change in `dotnet levee diff`
  ([A person's consent for a holder](docs/connections.md#a-persons-consent-for-a-holder),
  [the decision](docs/decisions/a-person-consents-for-a-holders-grant.md)).
- **`ISessionPrincipal`:** a principal naming the sign-in it came from (`SessionId`), which a person's consent for a holder
  is held to, refused without one; an app's signed-in record taking `string SessionId` declares it (`: ISessionPrincipal`).
- **A signed-in record whose `SessionId` defaults to none is made of a token naming none:** `string SessionId = ""` (or
  `string? SessionId = null`) holds none where the token carries no `sid`, as 0.18.1 said, where the generated mapping
  answered it 401; never of a token naming it blank or twice, and a required `SessionId` is still made only of one. A
  person's consent for a holder still refuses a principal naming no sign-in.
- **`OAuthConsentRequest.Holder`, `OAuthConsentCallback.Holder`:** the holder a person's consent was begun for, left out of
  their JSON where none; their positional constructors and deconstructors are as they were.

### Levee.EntityFrameworkCore
- **Consents no one decided on, and attempts, past their lifetime are swept** by Levee's jobs and by
  `LeveeSchema.SweepExpiredKeys` alike.

### Levee.Http
- **A consent the app confirms:** `AuthorizationCode<T>.FinishPendingAsync(callback)` keeps what the vendor answered beside
  the consent that stands, sent nothing but its reads of who consented, each marked action once (a user info and a
  mailbox's profile both, `[ProviderAction(..., Acts.Reads, ReadsWhoConsented = true)]`, `ProviderCredential.Pending(pending)`), until
  `ConfirmAsync(pending)` makes it the one sent in the app's own write, or `RejectAsync(pending)` forgets it beside it
  ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms),
  [the decision](docs/decisions/a-consent-confirmed-by-the-app.md)).
- **`AuthorizationCode<T>.GenerationAsync(grant)`** reads the generation that stands, opening nothing, and
  **`ProviderCredential.Granted(grant, generation)`** sends only under that consent.
- **One consent sent to a vendor's several hosts:** a provider registered `.AddLeveeGrantOf<TOwner>()` sends the grant
  `TOwner` keeps (`AddLeveeAuthorizationCode`) with `ProviderCredential.Granted(grant)`, to its own origin alone, on its own
  timeouts, logged, traced, billed and told as its own; one consent, one refresh at a time and one disconnect, through
  `AuthorizationCode<TOwner>`, hold for every host. A sharer with a credential of its own, one naming an owner without grants
  or one sharing another's is refused ([One consent, several hosts](docs/connections.md#one-consent-several-hosts),
  [the decision](docs/decisions/one-consent-sent-to-a-vendors-several-hosts.md)).
- **A 401 to a grant's token is logged as the grant's:** "answered 401 to its OAuth grant's token", where it named a
  client-credentials token.
- **`dotnet levee brief`** teaches one consent sent to a vendor's several hosts (`AddLeveeGrantOf<TOwner>()`), and its
  consent entry names a consent the app confirms and a person's consent for a holder.

### Levee.Testing
- **`LeveePostgres.BilledSendsHoldingAsync(scope, holder)`:** a held call's billed sends, read as that holder's call reads
  them (its own and those no holder's call made), where `BilledSendsAsync(scope)` reads as a call holding none; the
  scaffold's `PipelineFixture` has it too.

### Levee.Analyzers
- **LEVEE254:** a person's consent for a holder is begun and finished by operations that both declare
  `Holders = Holders.Consent`, under one access word, checked for every begin a consent mapping maps
  ([LEVEE254](docs/rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word)).
- **LEVEE215** passes a person's consent for a holder, and fires where one names no holder or partition.

### Docs
- **Open: a pending consent's identity token claims** (`sub`, `email`, `email_verified`, validated), and why it waits on
  validating the vendor's identity token ([the decision](docs/decisions/a-pending-consents-identity-token-claims.md)).

### Repository
- **The release before's schema is a snapshot of its own:** `tests/Levee.IntegrationTests/Upgrades/0.20.1`, upgraded twice
  to this release's.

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
