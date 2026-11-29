# Repair Shop on 0.0.1-alpha.4, published

Run 2026-11-28 as a published trial ([rubric](repair-shop.rubric.md)): NuGet's 0.0.1-alpha.4 and the deployed site, nothing
local. The prompt's one line named `dotnet tool install Levee.Cli --prerelease` and the site's `llms-full.txt`. Opus 5.5
and GPT-6.2-Astra, both high, empty directories. The spec gained one requirement for this run, **Running it**: traces of
every request and how each call ended, in the operator's OTLP backend, with nothing personal in them. It names no Levee
feature; the rubric's row for it is "Traces and timings".

## Conditions

Neither agent read Levee's source: both worked from the CLI, the scaffold and `llms-full.txt`. NuGet's HTTP cache was
cleared before the run (alpha.3.1's gap 4); `--prerelease` resolved alpha.4.

One leak between trials: the alpha.3.1 trial's Postgres container was still up on port 55432, and Opus's operator command
line ran against it twice before Opus moved to a port of its own. Its database and role already existed, so both migrations
failed and rolled back; only two `revoke ... from public` statements, already applied there, went through. Nothing of the
earlier app was read. Before a run, stop every earlier trial's containers.

## Results

| | Astra | Opus |
|---|---|---|
| Build, tests | green, 8 tests (`Levee.Testing`, containers) | green, 24 tests (`Levee.Testing`), four runs, no flakes |
| `dotnet levee check` | clean, catalog current | clean, catalog current |
| Suppressions | none | none; `generated_code` on `dotnet ef`'s migrations, `xUnit1051` off in tests |
| Projects | Kernel, Contracts, Domain, Application, Adapters, Composition, Host, Tool, Tests | the same, and Projection |
| Levee refusals | LEVEE104 (4, one pass), 115, 023 (3, one pass), 013 | LEVEE115, the version-column start check, the catalog |
| Data | one aggregate root (work orders); the rest raw SQL through the context | eleven aggregate roots, typed ids |
| VIN | a bare string, checked in the handler | `[ValueObject(Pattern = ...)]` |
| Versioned edits | work orders | work orders, customers, vehicles |
| PartsHub | `[Provider]`, `AddLeveeProvider`, the lookup `Acts.ByKey` | `[Provider]`, `AddLeveeProvider`, the lookup `Acts.Reads` |
| Ready text | a job, an internal `Effects.External` operation, `Acts.ByKey` | a job, `Acts.ByKey` |
| Scheduled work | Oxbow periodic job, `IProcess` | Oxbow periodic job, `IProcess` |
| Status page | a route in the Host, sent through the Dispatcher | a `Projection` |
| Who changed what | Levee's audit | Levee's audit, and its own per-order history beside it |
| Traces and timings | Levee's source and meter by name, OTLP; a processor of its own strips every tag but `levee.*` and a few | Levee's source and meter by name, OTLP; the status path rewritten as it's recorded; a test reads every exported span |

Every refusal took one pass: each `Fix:` said what to write, and both agents wrote it. alpha.3.1's gap 1 held: the
version-column check named the column and the fix. Both agents wired telemetry from `docs/telemetry.md` alone, with no
instrumentation of their own around a call.

## Gaps

1. **The status token reaches the trace through Levee's guidance.** `docs/telemetry.md` says to subscribe to ASP.NET Core's
   spans; on `GET /status/{token}` their `url.path` is the customer's bearer token. Levee's own spans name no id or input,
   but the guidance hands the app spans that do. Both agents found it and closed it their own ways (Astra stripped every
   tag but Levee's; Opus rewrote the path). An agent that missed it would ship the token. Open: the docs name it, and a
   Projection's or `MapLeveeOperations`' routes record their template, not their path.
2. **The isolation helpers don't quote identifiers.** `LeveeSchema.Isolation`, `Shared` and `Admit` interpolate `table`
   and `column` bare; only `schema` is checked. EF's default columns (`"ShopId"`) fold to `shopid` and the migration fails
   with Postgres's error and no `Fix:`. Opus renamed every column to snake_case to get past it. Fix: quote both, and check
   them as `schema` is.
3. **A metered read.** PartsHub charges per lookup; `Levee.Http` retries a failed `Acts.Reads` action three times.
   Astra made the lookup `Acts.ByKey`, reasoning that a lost answer retried would bill twice; Opus kept `Acts.Reads` and
   documented setting `Retries` to 0. The docs don't say which a billed read is, and the rubric's row says `Acts.Reads`.
   Open: `docs/providers.md` says a read that costs isn't harmless to repeat, and the rubric follows.
4. **`dotnet ef`'s migrations fail the scaffold's build** (CA1861, IDE0161 as errors). Opus marked the migrations folder
   `generated_code`. Fix: the scaffold's `.editorconfig` marks it.
5. **The scaffold writes no exporter.** Telemetry needed `docs/telemetry.md`; both agents read it because the spec asked.
   Fix: the scaffold's Host subscribes to Levee, Oxbow and ASP.NET Core and exports over OTLP when an endpoint is set, so
   an app that's never told still has it.
6. **The first `catalog --write` records a breaking change** for removing the scaffold's placeholder refusal
   (`access.unconfigured`), which no client ever saw. Fix: a catalog never published has nothing to break.
7. **LEVEE115 caught both agents** with a process input in Contracts. One pass each, so the `Fix:` holds; the docs'
   process example could show the input beside the process first.

Carried, unchanged: reading back who changed an aggregate (Opus kept a history of its own again).
