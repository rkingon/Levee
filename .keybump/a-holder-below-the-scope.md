---
bump: major
---

## Upgrading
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

## Levee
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

## Levee.EntityFrameworkCore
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

## Levee.Oxbow
- **A job carries its holder;** the queue's guard holds it to the transaction's caller (`levee.caller_holder`). A job queued
  before 0.17 is cancelled by a caller holding none, or one reaching every holder: an agent's key is answered `None` for it.

## Levee.Events
- **A drain reads the audit's `holder`,** and a schema not yet upgraded drains as before, every holder null.

## Levee.Analyzers
- **[LEVEE215](docs/rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations):** an input naming its
  holder (`IHeldOperation`) on an operation a client can call fails the build; it's `Internal = true`, or the holder is
  the caller's.
- **LEVEE004 refuses setting `levee.holder`, `levee.holders` or `levee.caller_holder` by hand,** and the app's SQL calling
  `levee_billed_send_*` or `levee_oauth_*`.

## Levee.Cli
- **`dotnet levee catalog` shows `holders: any`** for an operation reaching every holder (`every holder` in its table),
  and **`dotnet levee diff`** reports a change to it as breaking.

## Docs
- **[A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope)** and **[jobs](docs/jobs.md#an-operation-as-a-job)**:
  what follows the holder.
