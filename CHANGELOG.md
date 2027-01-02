# Changelog

## 0.37.0 (2027-01-02)

A person can delete their own account, and the tenant that's theirs alone with it, in one write of the app's. From its commit every token of theirs is refused wherever Levee checks one, and a sign-up at the same address is someone new. Each table held to a scope says in a migration what an ended tenant leaves: its rows removed, or kept for a stated reason and period, and rows no migration accounts for fail the ending rather than staying behind.

**Upgrading:**

- **Run this release's whole deploy before its Hosts:** Levee's schema (`UpgradeLeveeSchema`, in a new migration of the
  app's), every module again (Levee.ApiAccess 6, Levee.Identity 5, Levee.Inbound 5, Levee.Invitations 7, Levee.Plans 2,
  Levee.Webhooks 4), Levee's grants, then sign-in's store (`LeveeIdentitySetup.MigrateAsync`, adding
  `20270101000000_AccountEndings`) and its grants (`LeveeIdentitySetup.Grants`), which readiness asks for. A 0.37 Host
  doesn't start on an older module or store, whether or not the app ends anything, nor, where its catalog declares an
  ending, on a schema the upgrade didn't reach ([From 0.36 to 0.37](docs/deploying.md#from-036-to-037)).
- **The Tool's membership and mapping writes run at read committed**, Postgres's default: `LeveeOwner.GrantMembershipAsync`,
  `GrantParentMembershipAsync` and `AdoptClientAsync`, a platform write mapping a partition under a parent and
  `EnableScopeParents`' first mapping refuse another isolation level (SQLSTATE 25001).
- **Before the app ends a partition, each table held to a scope says what its rows become** (`KeepAfterEnding` or
  `RemoveAtEnding`, in a migration): a row left in a table declared neither fails that ending, and nothing checks before one
  meets it; a declaration before `UpgradeLeveeSchema()` fails the migration, naming the fix
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **Closing a tenant or deleting an account is offered once every Host, queue worker and Tool runs this release** and no
  process of the one before is left: an older writer isn't held from an ending, and an older Host goes on honoring an ended
  account's tokens. An app that deploys by rolling runs both side by side as it rolls, so it's two deploys: this release
  with no operation that ends one, then, once that has finished, the operation. Each call refuses, changing nothing and
  naming its fix, where the schema, a module or the grants are older.

### Levee
- **`IMemberships.EndAsync()`** ends the operation's partition from its own write declaring it (`[Operation(..., EndsPartition
  = true)]`): every member, the last owner included, its tenant roles, route claims and connections' OAuth grants, in every
  scope of it, and each installed module's rows. From its commit every unit of work in the partition is refused, its key
  for good ([A partition ended](docs/security.md#a-partition-ended)).
- **`scope.partition_held`:** an ending refused, nothing changed, while the partition is under a parent or a module holds it.
- **`scope.ended`:** a read, a write, a founding, a grant or a mapping in an ended partition.
- **`ICallerAccount.EndAsync`: a person deletes their own account**, from their own write's handler, with or without their
  tenant's ending (`IMemberships.EndAsync`) beside it, in either order: every membership of theirs removed in the same
  transaction, `scope.last_owner` where that leaves another partition or organization with no holder of the top role (judged as
  the write commits, everything rolled back), `account.person_only` for anyone but the person with their own token (a
  delegate, staff, a guest, a key, a client, a job or process, a write sent from inside another, an assistant's or an MCP
  call), and no write sent after it. Levee.Identity's; refused where a process doesn't activate its Host side
  ([An account ended by its person](docs/security.md#an-account-ended-by-its-person)).
- **`ICallerAccount.JudgeAsync`: the caller judged first**, awaited before the handler does anything no rollback reaches (a
  vendor's act): it refuses everything `EndAsync` would of who sent the write and of the deployment (`account.person_only`, a
  schema, grants or sign-in store from before, a process without Levee.Identity's Host side), changing nothing and holding no
  lock, the refusal failing the write even where the handler catches it. It doesn't promise the ending: `scope.last_owner`,
  `store.contention` and the tenant's own refusals come after.
- **`account.ended`**: every membership made for a subject whose account ended, whichever way in, one that waited on the
  ending included.
- **A process's step checks its partition before it acts** where the process is held to one, so a port's read or a long step
  doesn't follow another across the partition's ending; a read that fails snoozes the run, spending no attempt.

### Levee.ApiAccess
- **A partition ended revokes its API keys and registered clients, every scope's**, and is refused (`scope.partition_held`)
  while a credential receipt for one is open, which only the staff who asked may cancel
  ([A partition ended](docs/security.md#a-partition-ended)).
- **Nothing is issued into an ended partition:** a key or a client issued in its write after `EndAsync`, and one the platform
  issues, revokes, changes or redeems a receipt for there, is refused `scope.ended`; one begun before the ending commits first
  and is revoked by it.

### Levee.AspNetCore
- **The published catalog says `"endsPartition": true`** of an operation that may end its partition.

### Levee.Cli
- **`dotnet levee catalog` marks an ending ("ends it")**, and `catalog diff` calls one that no longer ends its partition
  breaking.

### Levee.EntityFrameworkCore
- **`migrationBuilder.KeepAfterEnding(table, reason, KeptFor.Days(n))`** (or `KeptFor.Ever`) and
  **`migrationBuilder.RemoveAtEnding(table)`**: what each table held to a scope keeps of an ended partition, or has Levee
  remove as the ending finishes. A row left in a table declared neither fails the ending, the tables named in the log; a
  table inheriting from another goes as its own declaration says, never its parent's
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **A subject's memberships ended, and none made again**: `levee_subject_end`, each partition's fence and mapping, each turn and
  the subject taken in one order, polled (`store.contention` past ten seconds); `levee_subject_ended` refuses every membership
  made after, by a trigger on both membership tables, so every way in (a Host of the release before included) holds to it; the
  top role judged at COMMIT, and the identity provider's ending of the account required beside it.
- **`KeepAfterEnding(table, reason, KeptFor.Days(n))` is a retention:** its rows of an ended partition are removed once n days
  have passed since the ending, never where another table's row references them; a table that can't be cleared is a
  warning in the log, and the rest are
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)).
- **A period is refused where it's declared** for a table that's partitioned, inherits or is inherited from, is isolated by
  more than one column, or carries a policy of the app's own: it's kept `KeptFor.Ever`, its rows the app's to remove.
- **`MakeAppendOnly` on a table kept for a period** admits Levee's removal of its rows past the period, by the installation's
  own expiry role alone (`levee_expiry_…`, non-login, made by the owner's migration as it declares the table; an owner that
  can't make roles is refused that declaration alone, its hint the SQL a role that can runs); the runtime role and any other
  function of the owner's are refused as before. The audit's tables are unchanged.
- **An ending's removal holds a row referenced through a key a policy hides from it, or a deferred one**, rather than
  cascading into what it can't see or failing at commit.

### Levee.Identity
- **An account's ending, recorded in the app's own transaction** (internal, for the account's deletion this release
  builds on): Levee's function `levee_identity_account_end`, the person's own call alone, writes it into sign-in's store
  once the provider proves, by a fresh nonce it wrote, that the app's transaction reaches the store it does; a store of
  the same names elsewhere, or a copy, is refused, nothing changed. An address staff grant bound to the person is revoked
  with it (never unbound, so the address's next account claims nothing), a domain grant loses only their link, and staff's
  match refuses an ended account, read with the subject held shared. The ending takes the subject polled, never queued,
  as a partition's fence does (`store.contention` after ten seconds). The module's schema is version 5.

### Levee.Identity.Host
- **`ICallerAccount` answered**: the memberships, then the account's ending in the same transaction once the identity login's grants
  for its proof, finisher and sweep are checked; the finisher runs once the write commits, the sweep where it fails.
- **An account ended is refused everywhere from its ending's commit**: every token of it as it's used (a person's with no
  sign-in of its own included, which now reads whether its account ended), a stream at its next recheck, introspection, a
  code's or refresh token's redemption, a web's recorded refresh answered again, the provider's cookie and every page and
  sign-in it reaches. A client's own token is unaffected. Its finisher erases the rest (its user, authorizations, tokens,
  consent requests, the codes and verifications sent to its addresses, but a spent one its vendor checked, kept until the
  sweep's hour as what refuses its reference again), taking the subject polled as the ending does, run
  again by the provider's sweep until nothing is left, and a sign-up at its address runs it first and is a new account.
- **A token bound to a partition is held to it** as it's used, at introspection and at its stream's recheck; at the token
  endpoint it's refused without ending the consent it came from.
- **Sign-in's store gains `identity.levee_account_endings` and `identity.levee_store_proofs`**
  (`20270101000000_AccountEndings`), which a Host of this release needs before it starts; readiness asks the identity role's
  grants on them, and DELETE on codes, challenges, consent requests and staff choices, always.

### Levee.Inbound
- **A partition ended settles each delivery still to process `refused`, code `scope.ended`**: a running job's writes are
  refused and its settle answered quietly, a delivery loaded or handed to the partition after is settled the same, and a
  replay is refused. A vendor's delivery for an ended partition is answered as declined and kept nowhere, and its polls and
  held sockets stop; `replayable` is false for an ended partition's.

### Levee.Invitations
- **A partition ended revokes its pending invitations**, and an invitation to it, or its acceptance, is refused
  `scope.ended`, its own write's after `EndAsync` included.

### Levee.Oxbow
- **A process of an ended partition ends once with `scope.ended`,** never retried: checked before its body runs, and, running
  as the partition ends, stopped at the first unit it's refused in there, with nothing of that run after it. With a discard,
  its end is recorded refused, `scope.ended`, the discard not sent. A job of it, a scheduled one and a pending discard end
  once the same way, a retry by hand too ([A job in an ended partition](docs/jobs.md#a-job-in-an-ended-partition)).

### Levee.Plans
- **A partition ended removes its plan, flags and settings**, refused while a row of another table references one, and the
  platform's `SetPlanAsync`, `SetFlagAsync` and `SetSettingsAsync` for it are refused `scope.ended`.

### Levee.Webhooks
- **A partition ended retires its endpoints and ends each delivery still to send unsent**, its outcome `scope.ended`: a
  claimed one opens nothing after, one on the wire finishes and records nothing after, and a replay is refused
  `scope.ended`. A subscription after `EndAsync` in the same write is refused.

### Levee.Analyzers
- **LEVEE293:** `EndsPartition = true` on a read, a subscription, a write in no partition (`Platform`, `Unscoped`, a
  parent's level) or a joining write fails the build ([LEVEE293](docs/rules.md#levee293-a-partition-is-ended-by-its-own-write)).
- **LEVEE004** refuses SQL of the app's calling the partition's fence or ending, or setting `levee.ends` or `levee.beside_of`.
- **LEVEE004 refuses SQL calling an account's ending** (`levee_subject_end`, `levee_identity_account_end`), as it does a
  partition's: only `ICallerAccount.EndAsync` ends one.

### Docs
- **[An account ended by its person](docs/security.md#an-account-ended-by-its-person)**: the shape, who may, the order its holds
  are taken in, and what to read first.
- **What's immediate when an account ends** in the sign-in guide, and the sweep's finisher
  ([Revoking, and what's immediate](docs/sign-in.md#revoking-and-whats-immediate)).
- **"Delete my account", end to end**, in an app where each person is a tenant of one: the person's own write judges its caller
  first (`ICallerAccount.JudgeAsync`, so an assistant's or an MCP call is refused before the vendor is reached), removes what
  a vendor keeps of them, copies their phone onto a kept agreement, then ends their tenant and their account, and the
  web signs them out; the docs' example runs it against Levee.Identity, its refusal for the last owner of another tenant
  included ([An account ended by its person](docs/security.md#an-account-ended-by-its-person)).
- **What an app decides when an account ends, and what it can't have yet:** what each table keeps, why and for how long
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)); staff deleting someone else's account,
  restoring one and a grace period, each an open decision.
- **[From 0.36 to 0.37](docs/deploying.md#from-036-to-037)**: the release's upgrade, in order.

## 0.36.0 (2027-01-01)

Stand-ins past the laptop. A staging or sandbox environment can answer any provider from its stand-in, one by one in its settings, so it runs with no vendor credentials and texts no one, while providers left real reach their staging APIs; Production refuses it. And a connected Levee platform's stand-in is typed by its contract, so one that drifts from the platform fails the build after the next `connect`.

**Upgrading:**

- **A connected platform's stand-in is typed:** each member of `I<YourPlatform>ApiStandIn` for an operation `connect`
  wrote takes its input and answers its result, `StandInAnswer<InvoicesInvoiceView>? InvoicesFind(InvoicesFind input, StandInRequest request)`,
  and a subscription's answers `StandInItems<T>`. Rewrite each member a stand-in answers: the build names every one left
  in the old shape, with the member it should be (LEVEE213). `request.Body<T>()` becomes `input`,
  `StandInAnswer.Json(HttpStatusCode.OK, record)` the record itself, and `StandInAnswer.Events(...)` frames
  `StandInItems<T>.Of(items)`. An operation a stand-in leaves out needs nothing.

### Levee.Http
- **A connected platform's stand-in answers as its contract has it** ([Another Levee platform](https://github.com/rkingon/Levee/blob/main/docs/providers.md#another-levee-platform)):
  its input handed to it from where it travels (a watch's from its query), a choice's case written with what names it,
  `StandInAnswer<T>.Success(null)` a null the contract takes and `Unit.Value` the platform's JSON, apart from `null`,
  which answers nothing. A subscription answers `StandInItems<T>.Of(items)`, then its end, `.ThenFails(error)` for the
  failure it ends with, or `Vendor.Refuses(error)` before it opens; Levee writes the platform's frames.
- **`StandInAnswer<T>.Success(value)`:** an answer of a value no conversion takes, a list or a map typed as its interface.
- **Stand-ins outside Development, by configuration** ([outside Development, by configuration](https://github.com/rkingon/Levee/blob/main/docs/providers.md#outside-development-by-configuration),
  [why](https://github.com/rkingon/Levee/blob/main/docs/decisions/stand-ins-outside-development-by-configuration.md)):
  - In any environment that's neither Development nor Production, each provider's `Levee:Providers:<name>:Uses` (`StandIn`,
    `Real`, `Off` or `Drop`) and optional `Scenario` decide what its sends reach. Unset is `Real`, so nothing changes for
    an app that configures nothing.
  - A provider Levee answers itself there reads no key and fetches no token. Its deliveries are captured, never sent, and
    logged by provider and action alone, with no body, recipient or path, so no code or address reaches a shared log. A
    person signs in there by a code a stand-in answers fixed, a vendor-checked code's, never from the log.
  - Each attempt Levee answers says so in its line, `answered 200 (33 bytes) by its stand-in's scenario 'rate_limited'`,
    and the Host's start logs one line naming each provider Levee answers itself and how.
  - An unknown provider, way or scenario, a scenario without `StandIn`, a stand-in missing (a delivery-only provider needs
    none), `Drop` for a provider whose action answers something, or a credential configured for a provider Levee answers
    itself refuses the start. The registration itself is never refused.
- **Production refuses a provider configured other than `Real`,** or with a `Scenario`, naming each on its own line. It
  and a configured way refused come before the settings' own check, so neither is reported as a key left unset.

### Levee.Analyzers
- **LEVEE213:** a stand-in's answer in another shape than the member its generated interface asks, which would compile as
  a method nothing calls ([LEVEE213](https://github.com/rkingon/Levee/blob/main/docs/rules.md#levee213-a-stand-in-answers-as-its-interface-asks)).

### Docs
- **Open: a platform's examples, carried by `connect`** for its consumers' stand-ins, so apps standing in one platform
  answer from its data rather than each writing their own; waits for a second consumer
  ([why](https://github.com/rkingon/Levee/blob/main/docs/decisions/a-platforms-examples-carried-by-connect.md)).
