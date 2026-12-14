---
bump: major
---

## Upgrading
- **Run `migrationBuilder.UpgradeLeveeSchema()` as the owner, then Levee's grants again** (`dotnet levee db grants`): the
  idempotency key, the once markers, the audit, billed sends and job ends gain the holder (keys widened in place, every row
  kept, each from before holding none), and the queue's guard checks a job's holder (`levee_oxbow_holds`). A schema not yet
  upgraded refuses a held call's idempotency key rather than answer it across holders.
- **Upgrade every process that works a queue before a producer enqueues a held job.** A worker from before reads no holder.
- **An app with agents restores them holding `job.Holder`** in its `IJobPrincipals` (or returns the job): a job restored
  holding another holder, or one where the job holds none, is cancelled.
- **A held table that keeps a `Sealed<T>`, an endpoint or an OAuth grant declares its holder** on its mapping
  (`e.HasScopeHolderIsolation(c => c.Holder)`), or the Host doesn't start. Give an existing credential row its holder in an
  operation (`Holders = Holders.Any`), not in SQL: the save seals it again under the holder; one moved in SQL no longer
  opens. Disconnect a row's OAuth grant before giving the row a holder, and consent again as the holder.

## Levee
- **A held call's `[Cached]` read is kept again,** under its holder beside its scope, a shared read's too
  ([a holder carried wherever the scope goes](docs/decisions/a-holder-carried-wherever-the-scope-goes.md)).
- **An idempotency key is its holder's:** the same key from two holders is two writes, never one's answer replayed to the other.
- **`JobPrincipal` is an `IHeldPrincipal`** (`JobPrincipal.Holder`): an agent's job and process run holding their holder,
  compared by holder as by scope wherever they run, are discarded and cancelled.
- **Manage ≠ use:** a sealed credential, an endpoint's path and an OAuth grant on a held row are sealed under its holder and
  opened only by a call holding it; an operation reaching every holder lists, rotates and disconnects them and opens none,
  refused `Opened by another holder` before anything is sent.

## Levee.EntityFrameworkCore
- **The audit, billed sends and once markers carry `holder` and `every_holder`;** the app's role reads a held call's record
  as its holder, a drain's role reads them all. A once marker and a vendor's idempotency key are a holder's own.
- **A long step's handover reads a held table** as its process's holder.
- **An OAuth grant's table may be held by holder.**

## Levee.Oxbow
- **A job carries its holder;** the queue's guard holds it to the transaction's caller (`levee.caller_holder`).

## Levee.Analyzers
- **LEVEE004 refuses the app's SQL calling `levee_billed_send_*` or `levee_oauth_*`,** or setting `levee.caller_holder`.

## Docs
- **[A holder inside a scope](docs/postgres.md#a-holder-inside-a-scope)** and **[jobs](docs/jobs.md#an-operation-as-a-job)**: what follows the holder.
