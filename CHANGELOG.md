# Changelog

## 0.22.0 (2026-12-24)

What a consumer's Google release hit, closed at Levee's end. A document goes to a vendor as its bytes or its parts
(`ProviderContent`: a Drive upload's metadata and file as multipart/related), on a grant as on any credential, written once
and held to its bound. A poll's cursor is bound to its root's consent: a reconnect, a new account or a grant replaced starts
the next poll fresh whatever the Worker saw, a root leaving the poll's filter keeps its cursor, and a confirm that continues
its consent (`ConfirmContinuingAsync`, the app's word after its read of who consented) carries it over, so a same-account
reconnect resumes rather than reading the mailbox again. A drain rejects what it can never deliver, a refusal on its own,
so one poison event no longer stalls the rest. An empty `HolderKey` names no holder, a grant store that doesn't answer is
`store.unavailable`, and Levee.Testing fails the grant store on demand (`AddLeveeGrantStoreFaults`), constructs refusals
(`LeveeRefusals`) and holds a job before it runs (`AddLeveeJobBarrier`). 0.22 has a release migration (`Levee022`) and
brings the events and inbound modules to versions 3 and 4; a 0.21 Host runs beside it on the upgraded database; the order
is [From 0.21 to 0.22](docs/deploying.md#from-021-to-022).

**Upgrading:**

- **The events module is at version 3:** where the app declares drains, the Tool installs the modules
  (`LeveeSchema.Modules(LeveeComposition.Modules)`) and a drain's grants before a 0.22 Host starts, as every deploy does;
  a 0.21 Host drains beside it ([From 0.21 to 0.22](docs/deploying.md#from-021-to-022)).
- **A grant store that doesn't answer is `store.unavailable`, no longer `provider.unavailable`:** a send whose token the
  store didn't decide or hand over in time, a refresh whose end it didn't answer, a consent whose code's spend or tokens it
  didn't keep, a pending consent's read of who consented, and a read of the consent standing. Both are transient
  (`Unavailable`); an app that read `provider.unavailable` as the vendor down sees Levee's own store apart now. A vendor that
  doesn't answer is `provider.unavailable` as before. A consent whose tokens weren't kept, the store silent once its code was
  spent, was `provider.consent_superseded`; it's `store.unavailable` (or `provider.credential_unavailable` where the key ring
  didn't seal them), and the user consents again.
- **0.22 has a release migration:** a new migration of the app's (`dotnet ef migrations add Levee022`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's), run
  before the Tool installs the modules: it adds a consent's line to Levee's grants and the confirm that continues one, and
  carries the fence at generation 0 below. Until it runs, Hosts start and poll as before, and a confirm declared continuing
  is refused with this fix ([From 0.21 to 0.22](docs/deploying.md#from-021-to-022)).
- **The inbound module's schema binds its cursors (version 4):** run the Tool's modules, as every deploy does. A polled
  cursor kept before has no binding: one of a root with an OAuth grant is read from nothing at its first claim (each such
  cursor, each child's, reads its first page again, once), one without a grant is adopted. Through the rolling deploy a 0.21
  Worker never claims a cursor a 0.22 one bound to a grant, and its fan-out sweeps only cursors none bound; roll every
  Worker to 0.22 for the guarantees to hold for every cursor ([the decision](docs/decisions/a-poll-cursor-bound-to-its-consent.md)).
- **A send fenced at generation 0** (`ProviderCredential.Granted(grant, generation)` with a generation read before any
  consent) is answered `provider.consent_required` while none stands, no longer `provider.consent_superseded`; it's still
  `provider.consent_superseded` once one does.

### Levee
- **`OperationFailedException(Error)` is public:** a drain sending each event as an operation rethrows a failed result,
  `throw new OperationFailedException(sent.Error)`, with no inner exception to invent; a refusal rejects that event, a
  transient failure retries the batch. `Result<T>.Value` still throws `InvalidOperationException` on a failed result.
- **`EventBatch.Id` of an event sent alone** is `{drain}.{source}.alone.{event}`, never the whole batch's.
- **`LeveeErrors.ProviderConsentDiscontinued`** (`provider.consent_discontinued`): a confirm declared as continuing a consent
  that isn't the one standing; nothing confirmed, the pending consent still waiting.
- **`LeveeErrors.ProviderRequestTooLarge`** (`provider.request_too_large`): a document's body larger than its provider sends
  in a call; nothing was recorded or sent.
- **The check refusing another holder's credential (`Opened by another holder`) names how a holder's OAuth grant is begun
  and finished** (its holder's own call, or a person consenting for it, `Holders = Holders.Consent`), and the briefs of a held
  principal, a drain and a pipeline test carry what 0.22 adds to each.
- **A null or empty `IHeldOperation.HolderKey` names no holder, whoever sends it:** an operation that names a holder only
  where it has one runs as its caller holds elsewhere, where a caller other than the platform was refused `scope.holder`
  before the key was read; the access request the app's policy sees holds no holder for it. A blank key is still refused,
  and so is a consent for a holder (`Holders.Consent`) naming none, its message now with its `Fix:`
  ([A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope)).

### Levee.Cli
- **The scaffold's `PipelineFixture` exposes `GrantStore`, and `Jobs` with jobs,** registered beside its other hooks.

### Levee.Events
- **An event its drain refuses no longer holds back the stream:** a drain that throws a refusal (an
  `OperationFailedException` whose error isn't transient, `access.denied`, `input.invalid`) has its batch sent again an event
  at a time, the refused event rejected with the error's code and message and the rest taken, where the batch was retried
  forever before ([An event a drain always fails on](docs/events.md#an-event-a-drain-always-fails-on)).
- **`DrainOptions.Attempts`:** a cap on a batch's transient failures in a row (null, never, by default), counted on the
  drain's cursor; at it, the batch is sent an event at a time, and an event failing alone while the rest is taken is
  rejected. A batch none of whose events is taken is retried whole, however long.
- **A rejection is counted by what rejected it:** `levee.events.rejected` carries `levee.rejected_by` (`drain`, `refused`,
  `attempts`, `unplaceable`), and the observed side's rejections are logged as the committed side's are.

### Levee.Http
- **A document sent as its bytes, or as parts:** `ProviderRequest.Post`, `Put` and `Patch` take a `ProviderContent`, to a
  path or a tenant's endpoint, with any credential, a grant's included: `ProviderContent.Bytes(mediaType, bytes)`,
  `ProviderContent.Related(...)` (`multipart/related`, a file's metadata `ProviderPart.Json(record)` then its bytes
  `ProviderPart.Bytes(mediaType, bytes)`, as Google's uploads take them) and `ProviderContent.FormData(...)` (each part
  `.Named(name, fileName)`). Written once per call, so every attempt and the send after a 401 carry the same bytes; held to
  every hold of a send; never logged. `ProviderOptions.MaxRequestBytes` (32 MiB) bounds it as written; a key in a member of a
  document is refused with where it goes instead. A stand-in reads it as `StandInRequest.Bytes`, `ContentType` and `Parts`,
  each a `SentPart` ([A document, sent as its bytes](docs/providers.md#a-document-sent-as-its-bytes),
  [the decision](docs/decisions/a-document-sent-as-its-bytes.md)).
- **A confirm that continues the consent it replaces:** `AuthorizationCode<T>.ConfirmContinuingAsync(pending, replaced)`,
  the app's assertion after its read of who consented that the same account was reached, confirms as `ConfirmAsync` does
  and carries the poll cursors bound to the replaced consent over to the new one in the same transaction, so a reconnect
  of the same account resumes its feed. Only the consent standing is continued: one disconnected, retired or never consented
  to answers `provider.consent_discontinued`, nothing changed ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms)).

### Levee.Inbound
- **A poll's cursor bound to its consent, kept when its root leaves the filter:** a cursor of a root with an OAuth grant is
  bound to the grant and the consent it was claimed under, never read or advanced under another whatever the Worker saw (a
  disconnect, a reconnect, a pending consent confirmed, the grant replaced), its read held to that consent, its page kept
  only under it; a root `where` leaves out keeps its cursor and resumes from it. A cursor is swept only when its row is gone
  or moved, its consent superseded, or a child's child no longer listed under a listed root
  ([A cursor bound to its consent](docs/inbound.md#a-cursor-bound-to-its-consent)).
- **A poll that loses its connection releases its claim:** a page read as its root left `where` (or moved) answered `Lost`
  and left its claim to its lease, so every poll until then answered held; its claim is released now, as the docs said.
- **A cursor carried by a continuing confirm** is claimed under the new consent and read on from where it was; a page read
  while the consent was continued is kept nowhere and read again from the cursor.

### Levee.Testing
- **`GrantStoreFaults` answers as the store's:** a send it fails is `store.unavailable`.
- **`VendorSend.Parts`:** a multipart body's parts as they arrived, each its `ContentType`, a form's `Name` and `FileName`,
  and its `Bytes`.
- **`AddLeveeGrantStoreFaults()`:** the grant store failing on demand for one scope, at a send's decision or its handoff,
  once (`FailNext`) or until the fault is disposed (`Fail`), as a store that doesn't answer does: a tool's unavailable path,
  tested, in a Host every test shares ([What Levee holds, failed or held by a test](docs/testing.md#what-levee-holds-failed-or-held-by-a-test)).
- **`LeveeRefusals`:** Levee's own failures for a test's fake: each code of `LeveeErrors` as the kind Levee answers it as
  (`Of`), the dispatcher's bug answer with its trace (`Internal`), and either thrown where no result carries it (`Failed`).
- **`AddLeveeJobBarrier()`:** the next run of one operation's job in one scope held before it runs, until the test releases
  it (`Hold<TOperation>(scope)`, `ReachedAsync`, `Release`): a state mid-flight read with no timed wait.

### Levee.Web
- **A consent's callback the store didn't answer** keeps its link, as before, and says that a retry may ask to begin again
  (where the code was spent before the silence).

### Levee.Analyzers
- **LEVEE023** holds a multipart's `ProviderPart.Json` record to the rule for a vendor's body.
- **LEVEE215 passes an `IHeldOperation` whose `HolderKey` is always null or empty** (a literal `null`, `""` or
  `default`), which names no holder, and refuses a consent for a holder whose `HolderKey` is, which names none.

### Docs
- **[A drain rejects what it can never deliver](docs/decisions/a-drain-rejects-what-it-can-never-deliver.md)**, built.
- Open, with why: a barrier at a process's step (a wait through the injected `TimeProvider` is a fake clock's to end); a read that records a write of its own; a read that waits on a lock and sees what committed meanwhile;
  LEVEE216 refusing a held row's grant handed to a port at build time; a held socket bound to its consent.
- **[A test's hold on Levee's own paths](docs/decisions/a-tests-hold-on-levees-own-paths.md)**, built.
- **A vendor that rewrites the id it was sent:** an `Acts.Once` action's landing looks up a marker the app sets and the
  vendor answers with (the send id in a custom header or a metadata field), `Unknown` on a miss where its search lags
  ([An action the vendor holds to no key](docs/providers.md#an-action-the-vendor-holds-to-no-key)).
- **Granted actions under `dotnet levee dev`:** a provider sent under an OAuth grant goes to its sandbox, an emulator or
  the vendor (`--real`), and its product behaviour is a pipeline test's on its faked wire ([Providers](docs/dev.md#providers));
  [a stand-in for granted actions under dev](docs/decisions/a-stand-in-for-granted-actions-under-dev.md) is open.
- **[A list of hard rules atop each guide](docs/decisions/a-list-of-hard-rules-atop-each-guide.md)**, open: a load-bearing
  constraint goes into a rule's `Fix:` or a `[Brief]`'s `Shape` instead.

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
