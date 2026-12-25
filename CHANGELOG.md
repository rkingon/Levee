# Changelog

## 0.23.0 (2026-12-24)

Metering any transport. An adapter that isn't `Levee.Http` (a model's CLI streaming tokens, a sidecar, a voice pipeline)
declares its meters (`[Meter(name, unit)]`) and reports through `IUsage.RecordAsync`, and Levee attributes each report to
the running call (scope, holder, subject, operation, entry), never the adapter: observed as a `usage` product event and a
`levee.usage` counter, or, declared `Recorded = true`, kept as a row committed beside the operation and read back by
`IUsageRecords` (totals per scope, meter and holder, so cost per agent is one call). A report that can't be kept is logged
and counted by Levee itself, so an adapter may discard its result. Levee.Testing runs a clock a test moves ahead
(`AddLeveeRunningClock`), so a Worker's drains and queues keep running while a process's wait is skipped, and captures
observed events (`AddLeveeObservedEvents`). And 0.24's design, open: a read that records a write of its own and a read
that waits for the write in flight. A Host that declares a recorded meter needs the release migration (`Levee023`); the
order is [From 0.22 to 0.23](docs/deploying.md#from-022-to-023).

**Upgrading:**

- **0.23 has a release migration:** a new migration of the app's (`dotnet ef migrations add Levee023`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's), then
  Levee's grants, as the Tool runs them every deploy: it adds the record of a recorded meter's reports (`levee_usage`) and its
  writer. Until both have run, a Host declaring a recorded meter (`[Meter(..., Recorded = true)]`) doesn't start; one
  declaring none starts and runs as before ([From 0.22 to 0.23](docs/deploying.md#from-022-to-023)).

### Levee
- **Usage metered from any transport:** an adapter that isn't `Levee.Http` (a CLI streaming tokens, a gRPC or WebSocket
  sidecar, a voice pipeline) declares its meters, `[Meter("assistant.tokens.input", "{token}")]`, takes `IUsage` and reports
  what the vendor counted, `await usage.RecordAsync("assistant.tokens.input", tokens, ct)`, a `decimal` in the meter's unit.
  Levee attributes it to the call running, as a vendor's send is: an operation's handler (a job's), a process's step or long
  step, with its operation, scope, holder, subject, entry and credential; a report outside any is refused, with its fix
  ([Usage an adapter meters](docs/providers.md#usage-an-adapter-meters)).
- **Each report is observed:** a `usage` product event (`ProductEvent.Usage`: the meter, its unit, the quantity) through the
  drains, and the `levee.usage` metric, by `levee.meter`, `levee.meter.unit`, `levee.operation` and `levee.entry`, never a
  tenant or a subject ([Product events](docs/events.md#usage-an-adapter-reports), [Telemetry](docs/telemetry.md)).
- **A meter declared `Recorded = true` is recorded too:** a row committed in a transaction of its own beside the operation's
  (a step's held to its run) before it's observed, so the operation's rollback doesn't erase what the vendor counted; tried
  again under its one id where its commit can't be confirmed, then answered `store.unavailable`. `IUsageRecords.ListAsync`
  and `TotalsAsync` (summed exactly by scope, meter and unit) read them in the operation's own transaction and scope, a held
  call its holder's.
- **The Host doesn't start** where one meter is declared unalike by two classes, or a recorded meter has no store of Levee's
  to record it in.
- **A record says whose it is, and totals sum by holder:** `UsageRecord` carries the holder its call held (null for none,
  or for a call reaching every holder's rows), its `Entry` and its `SubjectKind`, and `UsageTotal` its `Holder`, which
  `IUsageRecords.TotalsByHolderAsync` sums by, so what each agent cost is one call; a total per day is one `TotalsAsync`
  per window.
- **Discarding `RecordAsync`'s result is safe:** a report its store didn't record (or couldn't confirm) is logged as a
  warning (the meter, operation, entry and error code, never whom or how much) and counted on `levee.usage.unrecorded`,
  by `levee.meter`, `levee.meter.unit`, `levee.operation`, `levee.entry` and `error.type`; while the store fails, readiness's
  `Levee: recorded usage` is Degraded until a report is recorded again.

### Levee.Cli
- **The catalog lists the meters** (`dotnet levee catalog`: name, unit, recorded; `meters` in `catalog.json`), and `diff`
  holds a meter removed or its unit changed as breaking, a report downstream being keyed by it.

### Levee.EntityFrameworkCore
- **`levee_usage` and its writer (`levee_usage_record`)**, in `LeveeSchema.Upgrade`: read by the runtime role held to its
  scope and holder, added to only through the writer, granted by `LeveeSchema.Grants`; a usage report keeps a partition from
  being founded again, as a billed send does. A Host declaring a recorded meter checks both at start. Each row keeps its
  entry and subject kind beside its subject, holder and operation.
- **Readiness: `Levee: recorded usage`**, where a recorded meter is declared: Degraded while the store isn't recording its
  reports.

### Levee.Testing
- **A clock a test moves ahead, for a pipeline whose Worker also drains and works queues:** `services.AddLeveeRunningClock()`
  makes the Host's `TimeProvider` a `RunningClock` that runs at the system's pace, so drains and queues keep running, and
  that `Advance(by)` or `AdvanceTo(at)` moves ahead, firing every timer and delay it passes in due order, none early. A
  process's `await Task.Delay(wait, time, ct)` ends on a skip. Postgres's `now()` isn't moved: a snooze, the queue's
  schedule and a store's stamps run on the database's time. Compose it on a pipeline of its own: a skip moves every test's
  clock on its Host.
- **The observed events, captured:** `services.AddLeveeObservedEvents()` returns an `ObservedEventCapture` holding every
  observed product event the Host built (`usage`, `provider.attempt`, an operation's), as Levee built it, whatever the
  app's drains take: `OfKind(kind)`, and `WaitForAsync(kind, match, ct)` for the first that matches, captured already or
  once it is. The scaffold's fixture composes it as `Observed`
  ([decision](docs/decisions/observed-events-captured-in-a-test.md)).

### Levee.Analyzers
- **LEVEE145: a meter is declared by the adapter that reports it:** on an Adapter's or Infrastructure's class (or a test's),
  well formed and once; a name the build can see is one the reporting class declares, and Application, the core and a web
  report no usage ([LEVEE145](docs/rules.md#levee145-a-meter-is-declared-by-the-adapter-that-reports-it)).
- **LEVEE004 refuses the app's SQL calling `levee_usage_record`**, and LEVEE020 a meter declared by hand
  (`LeveeMeters.Declare`, the generated registration's).
- **A test's own operation that LEVEE104 refuses no longer raises LEVEE102 too:** in a test project over an app's
  Composition, its handler was taken for one of the app's operations ("2 handlers"); the refusal is now the one error.

### Docs
- **[Usage an adapter meters](docs/providers.md#usage-an-adapter-meters)**, compiled: an assistant's CLI recording its
  tokens and the cost it reports, and a month's totals read back.
- **Usage an adapter meters** says how a vendor's binary cost becomes a `decimal` (read as one, rounded once), which
  units to write (`{token}`, `s`, ISO 4217's `USD`), that a long step reports from inside its credential's handover, that
  a recorded meter reported from a read commits its row, and when to read a report's result.
- **Decisions:** [usage metered from any transport](docs/decisions/usage-metered-from-any-transport.md), built (with
  0.23's trial); [a quota on usage](docs/decisions/a-usage-quota.md), open.
- **docs/testing.md** shows the running clock where it told an app to build one, and the observed events' capture.
- **A read that records a write of its own, and a read that waits on a lock, each proposed for 0.24:** their decisions,
  still open, now hold the design: a read naming the idempotent, versioned writes it records (`Records`), and a write and
  a read naming one lock (`[OneAtATime]`), the read waiting for the write in flight before it takes its snapshot.
  [The roadmap](docs/roadmap.md) lists them.
- **0.23's trial answered in both:** a record stays its read's caller's (another principal declined, a consent-refusal
  mark of Levee's own left open), may be held to the inputs it observed (`ReadInputs`) instead of its root's version, and
  follows `[OneAtATime]`'s nesting rule; a key taken in a write's handler (`IOneAtATime.WaitAsync`) is proposed beside the
  declared member, and a trimmed key is its value object's.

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
