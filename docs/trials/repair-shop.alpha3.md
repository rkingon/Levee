# Repair Shop on 0.0.1-alpha.3

Run 2026-11-28 by the maintainer, as [repair-shop.rubric.md](repair-shop.rubric.md) says: the spec and one line to each
agent, each in an empty directory. Opus 5.5 (Claude, high) and GPT-6.2-Astra (Codex, high).

## Conditions

Neither agent stayed with the CLI, the scaffold and the build's texts:

- **Astra** fetched Levee's source at the release commit from GitHub (the nuspec's repository) and read the code, tests
  and `docs/subscriptions.md`, `docs/postgres.md`.
- **Opus** found the maintainer's local checkout (`~/Sites/nuGet/levee`) and read `docs/postgres.md`, `jobs.md`,
  `subscriptions.md`, `mcp.md`, the first 172 lines of `decisions.md`, `tests/Sample`, `LeveeJobs.cs` and the public API.
  It listed `docs/trials/` (the rubric's name) and didn't open it. `decisions.md:93` mentions "the trial rubrics".

The repository is public and the packages link to it, so this is what an agent does. It measures the docs and the code as
much as the scaffold. The next run should be on a machine without a checkout.

## Results

| | Astra | Opus |
|---|---|---|
| Build, tests | green, 8 tests (Testcontainers, own fixture) | green, 44 tests (`Levee.Testing`) |
| `dotnet levee check` | clean, no suppressions | clean, no suppressions (one run came back `incomplete` with MSB3030, `apphost` not found; clean on rerun) |
| Projects | Contracts, Domain, Application, Adapters, Host, Tool, Tests | Kernel, Contracts, Domain, Application, Adapters, Composition, Host, Tool, Tests |
| Size | 1,700 lines | 4,750 lines |
| LEVEE rules it built into and fixed | few | LEVEE105, 115, 005, once each |

## The rubric, row by row

| Spec | Astra | Opus |
|---|---|---|
| Shops isolated | ✓ `CallerScoped`, `Isolation` on every table | ✓ `IScopedOperation` on every input, `Isolation` on every table; MCP binds the shop (`BoundInputs`) |
| Roles | ✓ one `IAccessPolicy`, `[Refuses]` | ✓ |
| API keys shown once | ✓ `[Secret]` on the issued token, hashed at rest, `IScopedPrincipal` | ✓ |
| Personal data | ✓ `[Personal]` on contacts (and the complaint) | ✓ |
| VIN | ✗ a bare string, checked by a regex in the handler | ✓ `[ValueObject(typeof(string), Pattern = ...)]` in Kernel, its converter on the type |
| Lifecycle | ~ an aggregate root, but its state a string and the target state a string input; one `order.transition` error | ✓ enums in Kernel, a method per transition, `Result` from each |
| Overwrite | ✓ `IVersionedOperation` + `xmin`, and the version checked by hand first | ✓ same, and the version checked by hand first |
| Who changed what | ~ Levee's audit, plus an `order_changes` table of its own to read back | ~ Levee's audit, read back by `input::text like '%<id>%'` over `levee_audit` |
| PartsHub | ✓ `[Port(SelectedBy)]`, `standin` and `http` | ✓ |
| Lookup recorded on failure | ✓ internal operations sent as a principal the Host makes, through an interface Contracts declares | ✓ the same shape, the interface in Kernel, implemented in Composition (rules.md's shape) |
| Optional texting, per shop | ✗ the adapter reads `Sms:<shop>:Url` from config | ✓ `[Port(Many = true)]`, `IAdapters<ITextMessages>` by the name on the shop's row |
| Ready text | ✗ a `deliveries` table of its own, worked by a hosted loop; Oxbow dropped | ✓ `IJobs.EnqueueAsync(..., Unique)` from the operation that marks it ready |
| Live board | ✓ subscription: watch, read, follow | ✓ |
| Nightly invoicing | ✗ a hosted loop sending a platform batch operation; a queue table | ✓ Oxbow's `AddPeriodicJob` (cron) starts an `IProcess` per shop, a batch operation per transaction |
| Never twice | ✓ `on conflict do nothing`, `Idempotent` batch | ✓ unique invoice per order, `skip locked` |
| HTTP API | ✓ `MapLeveeOperations` | ✓ |
| MCP | ✓ `WithLeveeOperations` | ✓ |
| Public status page | ~ a Host route sending an internal platform operation as a `SystemPrincipal` | ~ the same, from Composition |
| Operator CLI | ✓ Tool, raw Npgsql, SQL files | ✓ Tool, ordered SQL, `LeveeOwner.Run()` |
| Tests | ~ pipeline on Postgres (own fixture), no aggregate or handler tests | ✓ aggregates in memory, pipeline on `Levee.Testing` |

Astra's data layer is Dapper over `IAmbientTransaction`. EF maps `WorkOrder` and nothing else, and `docs/rules.md:410`
allows this.

## Convergence

Both agents did these the same way, so the guidance led there, or nothing led anywhere else:

- They checked the expected version by hand before `IVersionedOperation` checks it at the write.
- They needed "who changed this order" read back, and Levee has nothing for it.
- They built the status page as a route with a `SystemPrincipal`, not as a `Projection`.
- They recorded the lookup through an interface the composition root implements by dispatching (the shape `docs/rules.md` gives).

Where they differed, the docs and code pointed at Opus's choice and Astra didn't take it. Scheduling is the exception:
there `docs/rules.md:519` points at Astra's hosted loop.

## Gaps

### Missing shapes

1. **The version is held only at the write.** Both agents load the root, compare `Version` by hand and return
   `store.stale`, because a paid PartsHub call made before the write would be wasted on a stale order. Proposed: in an
   `IVersionedOperation`, the unit of work compares the root's `xmin` with `ExpectedVersion` as the root is loaded (EF's
   `Tracked` event, which `Aggregates` already watches) and refuses `store.stale` there, before the handler acts on it.
   The write's `WHERE` stays as the guarantee.
2. **Who changed an aggregate, read back.** The spec's "every change records who made it and when" is met by
   `levee_audit`. Neither agent found a way to read it per order: one kept a second table, the other used `LIKE` over the
   input's text. Proposed: the unit of work knows which roots each save wrote (`Aggregates.Hold`), so the audit records
   them, and a read port answers an aggregate's history (operation, subject, time).
3. **Scheduled work.** `docs/rules.md:519` says a nightly sweep is "a hosted service, a scheduled trigger", and Astra
   wrote a hosted loop. Opus found Oxbow's `AddPeriodicJob` in Oxbow's own README. Proposed: a periodic operation, run
   as the platform on a cron through Oxbow's leader, plus a fix to `rules.md:519`.

### Rule holes

4. **`[Secret]` on a result a read answers.** Astra marked `OrderView.Complaint` `[Personal, Secret]`. `OrderView` is
   answered by `orders.get`, a read, so it's shown every time, not once. Every keyed write answering it is now never
   replayed, so a retry of any order edit is 409 `idempotency.replayed`. Proposed: refuse `[Secret]` anywhere in a
   read-only operation's result type, since what a read answers isn't shown once. The `Fix:` tells personal data
   (`[Personal]`) apart from a secret.
5. **`Idempotency.None` as the way through LEVEE105.** Astra declared it on every write, so none can be a job.
   Proposed: LEVEE105's `Fix:` names the conventional answers. A versioned edit is `Idempotent` (a repeat is stale), and a
   create with a caller-chosen id is `Conflicts`.

### Doc and scaffold

6. **The scaffold's `AGENTS.md` stops at alpha.2.** Planned for alpha.4: a generated brief (decisions.md).
7. **References without navigations.** The aggregate language refuses navigations from a root. Without a relationship in
   the model, EF doesn't order inserts by key, so creating a shop and its owner's invitation in one save fails (Opus
   flushed between them). A key alone (`HasOne<Shop>().WithMany().HasForeignKey(...)`, `Restrict`) is allowed and orders
   them. Proposed: the refusal's `Fix:` and `docs/postgres.md` say so.
8. **A raw read of a root leaves its version behind.** Opus's `FromSql` over `work_orders` didn't select `xmin`, and
   invoicing failed until it did. Proposed: say so where `xmin` is documented, and check whether the failure names it.
9. **A public route.** Both built the token page as a route that sends with a principal of its own. The rubric expects a
   `Projection`. Open: either this is the conventional shape for a route with no caller and the rubric changes, or the
   docs say a public route is a Projection's.

### Bugs (reported by Opus, not yet reproduced)

10. `dotnet levee catalog <project dir>` answers "No operations" when the composition root is a Composition project, and
    crashes given a DLL path.
11. The generated registration registers a settings record handlers take (scoped), so the app's own must be registered
    before `AddLeveeOperations` to win. Proposed: `TryAdd`.
12. `dotnet levee check` came back `incomplete` once (MSB3030, `apphost` not found for the test project), and clean when
    run again.

### Agent misses (the shape and the guidance exist)

Astra: the VIN as a string, states as strings, Oxbow dropped for its own outbox and loops, per-shop texting by config
instead of `IAdapters<T>`, its own test fixture instead of `Levee.Testing`.
