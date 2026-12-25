# Changelog

## 0.24.0 (2026-12-25)

Signing in for B2B, and as your own people. `o.SignIn.InviteOnly()` makes an account only for the address a first sign-in
just proved where a pending invitation names it, so the wrong Google account picked from an invitation is told who it is
and makes nothing; the invitation's link tells the provider who's expected (`loginHint`, passed on as `login_hint`), and an
accept that names its invitation answers `invitation.another_address` to the wrong account rather than "no invitation".
`o.SignIn.ExternalLogins().NewWithoutAsking(GoogleDefaults.AuthenticationScheme)` skips "new here?" for an app where a person
can't have an account another way. Under `dotnet levee dev`, the Host's `Identity:Dev:People` declares who a team signs in
as, claims and all, each a single choice on the dev provider's page, their account made at their first sign-in. The read
design proposed for 0.24 moves to 0.25.

**Upgrading:**

- **Levee.Invitations' schema is at version 5:** run the 0.24 Tool's modules (`LeveeSchema.Modules(LeveeComposition.Modules)`)
  and grants, as every deploy does, before rolling 0.24 Hosts that compose invitations: a 0.24 Host refuses to start on an
  older one. A 0.23 Host runs beside it ([From 0.23 to 0.24](docs/deploying.md#from-023-to-024)).

### Levee
- **`IAcceptsInvitation`:** an accepting write (`Joins = Join.Invited`) names the invitation its link carried, and accepted by
  an account that doesn't hold the address it's pending to, it's refused `invitation.another_address`, the address masked in
  its message, rather than `scope.uninvited`: the page can say "you're signed in as another account". Nothing is accepted,
  linked or merged ([Invite-only](docs/sign-in.md#invite-only)).
- **`sign_in.uninvited`:** a first-party sign-in of an address no invitation names, under invite-only: no account was made
  ([errors](docs/reference/errors.md)).

### Levee.Identity.Host
- **`o.SignIn.InviteOnly()`:** a first sign-in makes an account only for the address it just proved (a code's, or the email
  an external login's provider vouches for) where a pending invitation names it. Anyone else is told who they proved they
  are and that no account was made, and nothing is: the external login's page offers "Use another account" and, to someone
  with an account, adding the login to it. An account that exists signs in as it did. Guests, a way to register with no
  address to prove, or no Levee.Invitations composed refuse the start beside it
  ([Invite-only](docs/sign-in.md#invite-only), [the decision](docs/decisions/invite-only-sign-in.md)).
- **`login_hint` reaches an external login's provider:** the authorization's hint, or the address a person typed, is sent
  on with Google's, Microsoft's and OpenID Connect's challenge, so the provider preselects the account; `ExternalLoginState.Another`
  asks it again with `prompt=select_account`.
- **`SignInMethods.NewWithoutAsking(scheme)`:** a scheme added at start whose login no account holds makes the account at
  its first sign-in, never asking "new here, or add to an account?"
  (`o.SignIn.ExternalLogins().NewWithoutAsking(GoogleDefaults.AuthenticationScheme)`), for an app where a person can't have
  an account by another way in; a name the sign-in page doesn't offer refuses the start
  ([Sign-in methods](docs/sign-in.md#sign-in-methods),
  [the decision](docs/decisions/a-start-schemes-first-sign-in-makes-the-account-without-asking.md)).
- **The dev sign-in page offers the people an app declares:** `Identity:Dev:People` in the Host's
  `appsettings.Development.json` lists who a team signs in as under `dotnet levee dev`, each an email or a subject, a name
  and claims, offered first on the dev provider's page as a single choice, their account made at their first sign-in without
  asking; `dotnet levee dev signin --as` naming one's email or subject signs in as that person, claims too. A person the
  page couldn't take, or a subject declared twice, refuses the start. The page fills its email with the authorization's
  hint ([sign in](docs/dev.md#sign-in),
  [the decision](docs/decisions/the-dev-sign-in-page-offers-the-people-an-app-declares.md)).

### Levee.Web
- **`/sign-in?loginHint=<address>`:** the web's sign-in tells the provider who's expected (an invitation's link), carried
  through its same-site step; only ever a prefill ([Webs](docs/web.md)).
- **`sign_in.uninvited`** from `SignInWithProofAsync` and `SignInWithCodeAsync` under the provider's invite-only.

### Docs
- **[Invite-only](docs/sign-in.md#invite-only)**, with the Examples' invitation email linking to the web's sign-in with its
  address as the hint and its accept naming the invitation.
- **The roadmap's read design moves to 0.25:** a read that records a write of its own and a read that waits for the write
  in flight stay open, proposed for 0.25.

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
