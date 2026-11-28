# Repair Shop on 0.0.1-alpha.3.1

Run 2026-11-28 against `release/0.0.1-alpha.3.1` at `c6969d6` (all four fix lanes merged), packed as
`0.0.1-alpha.3.1.dev.202611281714` into a local feed named in the prompt's one line. It used the same spec, the same two
agents (Opus 5.5, GPT-6.2-Astra) and empty directories, and the alpha.3 trial's apps and briefs were moved out of reach. The
alpha.3 run is [repair-shop.alpha3.md](repair-shop.alpha3.md).

## Conditions

- **Opus** read only the docs site, which is built from `main`, so it read alpha.3's docs against alpha.3.1's packages.
- **Astra** found the maintainer's checkout and read the alpha.3.1 source at the packages' commit (`git archive c6969d6`),
  and Oxbow's source beside it.

## Results

| | Astra | Opus |
|---|---|---|
| Build, tests | green, 8 tests (`Levee.Testing`) | green, 25 tests (`Levee.Testing`) |
| `dotnet levee check` | clean, no suppressions | clean, no suppressions (EF's own `#pragma` in generated migrations) |
| Projects | Contracts, Domain, Application, Adapters, Infrastructure, Host, Tool, Tests | Kernel, Contracts, Domain, Application, Adapters, Projection, Composition, Host, Tool, Tests |
| LEVEE rules hit | LEVEE013 (5), LEVEE115 (2) | LEVEE114, 005, 003, 002 (one each) |

## What moved since alpha.3

| Spec | Astra, alpha.3 → alpha.3.1 | Opus, alpha.3 → alpha.3.1 |
|---|---|---|
| Overwrite | version checked by hand → `IVersionedOperation<Guid>`, no hand check | version checked by hand → `IVersionedOperation<WorkOrderId>` (a typed id in Kernel), no hand check |
| Nightly invoicing | hosted loop → Oxbow periodic job, an `IProcess` per shop, a `StepAsync` per batch | unchanged: periodic job, `IProcess` per shop |
| Ready text | own table and loop → `IJobs.EnqueueAsync` from the transition | unchanged: a unique job |
| VIN | bare string → `[ValueObject]` with its converter | unchanged: `[ValueObject]` in Kernel |
| Tests | own fixture → `Levee.Testing` | unchanged |
| Data layer | Dapper over `IAmbientTransaction` → the context's `SqlQuery`/`ExecuteSql` | EF repositories |
| Status page | a Host route as a `SystemPrincipal` → an HMAC-signed link and a principal scoped to that one order | a route in Composition → a `Projection` (`RepairShop.Web`) |
| Last-owner race | none → the shop's row locked for update | (not rechecked) |
| Who changed what | own table → own table | `LIKE` over `levee_audit` → the same, behind an `IAuditTrail` port |
| Lookup recorded | begin and finish around the call → the same | recorded once PartsHub answers → the same: a lookup abandoned before the answer still isn't recorded |
| Order state | strings → strings | enums → enums |

The fixes did what they were for. Neither agent checks the version by hand any more, both put scheduled work on Oxbow and
a process, and the typed-id refusal led Opus to `WorkOrderId`.

## New gaps

1. **The scaffold's Host works no queue.** `dotnet levee new` writes `AddLeveeOxbow().AddLeveeJobs()` with no queues, and
   Levee then treats the process as one that only enqueues (`SkipUnknownKindCheck`, no workers). Jobs and processes are
   inserted and never run, and nothing says so. Opus found it by watching jobs sit. Fix: the scaffold configures the
   default queue (and says why), and the docs say a process that works no queue runs nothing.
2. **A missing `AddLeveeOxbow` reads as a row-level security problem.** Without it, the isolation check at start names
   Oxbow's tables as lacking row-level security and suggests isolating them. The fix it should give is registering Oxbow
   (or not installing its tables). Fix: when the unprotected tables are Oxbow's own, say so.
3. **A Tool can't share a Composition that maps a Projection.** A Tool may reference "what a Host sees but Client and
   Projection", so an app whose Composition maps a Projection (Opus's status page) can't reuse its composition in the
   operator CLI, and wires a second, smaller one. Open: let a Tool reference a Composition, or split the mapping from the
   registration.
4. **`Conflicts` declared on creates whose id Levee picks.** Astra declared every create `Conflicts`, but its ids come
   from `context.NewId()`, so a repeat makes a duplicate instead of a conflict. The alpha.3.1 LEVEE105 text names
   `Conflicts` for "a create whose caller picks the id", and the build can't tell who picks it. Fix: sharpen the text
   (`Conflicts` needs a natural key or a caller-chosen id in the input), or hold.
5. **`[Personal]` on a result does nothing.** Both agents mark view fields `[Personal]`. Results aren't audited, so the
   mark is inert, and it reads as protection. Open: refuse it there, as LEVEE116 does `[Secret]` on a read, or define what
   it means on a result.
6. **The docs site lags the packages.** The scaffold's `AGENTS.md` links pages (`jobs#scheduled-work`) that the site,
   built from `main`, doesn't have until the release merges. That resolves on release, so the release must deploy the site.

Carried to alpha.4, unchanged: reading back who changed an aggregate (both agents built it themselves again), and
recording an outside call before it's made (Opus's lookup still isn't recorded when it's abandoned).
