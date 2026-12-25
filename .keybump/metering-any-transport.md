---
bump: minor
---

## Upgrading
- **0.23 has a release migration:** a new migration of the app's (`dotnet ef migrations add Levee023`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's), then
  Levee's grants, as the Tool runs them every deploy: it adds the record of a recorded meter's reports (`levee_usage`) and its
  writer. Until both have run, a Host declaring a recorded meter (`[Meter(..., Recorded = true)]`) doesn't start; one
  declaring none starts and runs as before ([From 0.22 to 0.23](docs/deploying.md#from-022-to-023)).

## Levee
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

## Levee.EntityFrameworkCore
- **`levee_usage` and its writer (`levee_usage_record`)**, in `LeveeSchema.Upgrade`: read by the runtime role held to its
  scope and holder, added to only through the writer, granted by `LeveeSchema.Grants`; a usage report keeps a partition from
  being founded again, as a billed send does. A Host declaring a recorded meter checks both at start.

## Levee.Cli
- **The catalog lists the meters** (`dotnet levee catalog`: name, unit, recorded; `meters` in `catalog.json`), and `diff`
  holds a meter removed or its unit changed as breaking, a report downstream being keyed by it.

## Levee.Analyzers
- **LEVEE145: a meter is declared by the adapter that reports it:** on an Adapter's or Infrastructure's class (or a test's),
  well formed and once; a name the build can see is one the reporting class declares, and Application, the core and a web
  report no usage ([LEVEE145](docs/rules.md#levee145-a-meter-is-declared-by-the-adapter-that-reports-it)).
- **LEVEE004 refuses the app's SQL calling `levee_usage_record`**, and LEVEE020 a meter declared by hand
  (`LeveeMeters.Declare`, the generated registration's).

## Docs
- **[Usage an adapter meters](docs/providers.md#usage-an-adapter-meters)**, compiled: an assistant's CLI recording its
  tokens and a computed cost, and a month's totals read back.
- **Decisions:** [usage metered from any transport](docs/decisions/usage-metered-from-any-transport.md), built; [a quota on
  usage](docs/decisions/a-usage-quota.md), open.
