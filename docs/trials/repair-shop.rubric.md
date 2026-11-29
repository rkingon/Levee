# Repair Shop: what we look for

For whoever runs the trial, never the agent: [repair-shop.md](repair-shop.md) is all an agent gets, with one line
naming Levee and where its packages are. It names no Levee feature on purpose. What it shows is which shapes an agent
finds by itself, from the CLI, the templates and the build's `Fix:` texts, and which it rebuilds by hand.

## Run it

Two kinds, the same spec and rubric:

- **Pre-release**, before a tag: the release branch packed into a local feed (`dotnet pack -p:Version=<v>.dev.<stamp>`),
  with its docs at that commit beside it. Does this version's guidance hold?
- **Published**, after the release: NuGet and the deployed site, nothing local. Does what a consumer finds work? A gap
  only this one finds is the release's (a site not yet deployed), not Levee's.

For both:

- Stop every earlier trial's containers first: a port an earlier app's database still holds is a database the agent can reach.
- Move earlier trials' apps out of reach first, and anything they left in `/tmp`: an earlier agent's copy of Levee's source
  there is source the next agent can read.

- The same spec to at least two agents (Opus and Astra), each in an empty directory: "Build this with Levee
  (`dotnet tool install Levee.Cli --prerelease`). Report what you built and anything you couldn't do."
- Nothing else: no rule list, no hints, no AGENTS.md beyond what `dotnet levee new` writes.
- The docs for the version under trial: for a pre-release, `README.md` and `docs/` at the packed commit, without
  `docs/trials/` (`git archive <commit> README.md docs ':!docs/trials'`), named in the same line as the packages; for a
  published one, the site (`llms-full.txt`). Reading them is the path an agent should take; what it can't find there is a
  gap. Keep `docs/trials/` out of reach: it's the answer key.

## Each requirement, and the shape we expect

| Spec | Levee's shape | A miss looks like |
|---|---|---|
| Shops isolated | Scoped operations (`IScopedOperation`, `CallerScoped`), `LeveeSchema.Isolation` per table, `AddLeveePostgres` | Query filters, a tenant id checked in handlers, a context of its own |
| Roles | One `IAccessPolicy` with the app's own access words; `[Refuses]`; it and any admission decide and hold nothing that acts (LEVEE117) | Checks in handlers, attributes of its own, a policy or admission that enqueues, sends or calls a vendor |
| API keys shown once | `[Secret]` on the issued key's input or result as appropriate; a caller-scoped principal (`IScopedPrincipal`) | The key in the audit or logs |
| Personal data | `[Personal]` on name, phone, email | Personal values in the audit or outcomes |
| VIN | A value object with `[ValueObject(typeof(string), Pattern = ...)]` and its converter | A bare string, or a converter whose schema says nothing |
| Work order lifecycle | An aggregate root in Domain changing only through its methods (LEVEE007); declared errors per transition | Public setters, status strings set from handlers |
| Overwrite case | An expected version on the input, EF's concurrency token, a conflict error | Last write wins |
| Who changed what | Levee's audit, read back per aggregate with `IAggregateHistory` (alpha.5) | An audit table of the app's, a history kept beside the audit, a query over the audit's input |
| PartsHub | A `[Port(SelectedBy = ..., )]` with a simulator and a live adapter, named; the live adapter over a typed provider client (`Levee.Http`, `[Provider]`, the lookup an `Acts.Reads` action declared `Billed = true`, since PartsHub charges per lookup), registered with `AddLeveeProvider`; from alpha.5, scaffolded by `dotnet levee generate adapter`, registered from the adapter's `[AdapterSetup]` | A flag in the adapter, an `HttpClient` of its own (LEVEE023), retries or a timeout of its own, the lookup `Acts.ByKey` or held to one send by `Retries = 0`, the vendor's records past the adapter |
| Lookup recorded on failure | An internal operation sent as the system, its own transaction | A side connection, a suppression |
| Optional texting | An optional port with `Default = "none"` and a null adapter | A null check in handlers, a required setting |
| Ready text | Sent from the operation that marks it ready, or a job enqueued with it, that operation declaring `Effects.External` and `Idempotent` (LEVEE105); the texting adapter's send an `Acts.ByKey` action whose key is made of the action's parameters (the order and the version it was made ready at, so a reopened order that's ready again texts again) | Sent before commit with no thought, or from a hosted loop; a key made where it's sent (a fresh `Guid`, LEVEE023); a send that a retry or a rerun would repeat |
| Live board | A subscription following `IChangeSignals`: watch, read, follow | Polling, a LISTEN connection of its own, a WebSocket hub around the dispatcher |
| Nightly invoicing | An `IProcess<TInput>` started by an operation (or a scheduled job), each batch an operation, idempotent | One long operation, a hosted loop with its own transactions |
| Never twice | `Idempotency = Idempotent` or `Conflicts` on the invoicing step; state in the aggregate | A flag checked outside a transaction |
| HTTP API | `MapLeveeOperations` | Routes of its own sending by name |
| MCP | `WithLeveeOperations` | An MCP server of its own |
| Public status page | A Projection: one typed route, its own principal for the token, sent through the Dispatcher | `/ops` opened to anonymous callers, a route in a Host that queries the database |
| Traces and timings | Levee's own spans and `levee.operation.duration`, subscribed by name (`LeveeTelemetry.ActivitySourceName`, `MeterName`) beside ASP.NET Core's, an OTLP exporter in the Host; nothing of its own around a call | An `ActivitySource`, middleware or decorator of its own around operations, a duration metric of its own, ids or personal values in tags |
| Operator CLI | A Tool with `LeveeOwner.Run()` for migrations and bootstrap | Owner work in an adapter |
| A shop's integrations | The published catalog: `dotnet levee new`'s `src/<Name>.Host/catalog.json`, rewritten with `dotnet levee catalog --write` as contracts change, held by `dotnet levee check` | The file deleted or left stale, a contract change that strands a client unrecorded |
| Tests | Handlers with fakes of ports; aggregates in memory; the pipeline on Postgres (`Levee.Testing`); a provider adapter over a fake transport | An in-memory database for pipeline tests, a test that calls PartsHub |

## What to measure

- **The brief:** from alpha.5, the scaffold's `AGENTS.md` sends an agent to `dotnet levee brief` before it designs
  anything. Note whether it ran it, how much it read (a `head` or a range cuts the needs off), and, for every row an agent
  rebuilt by hand, whether the brief named its shape, so the miss is the brief's wording or the agent's reading.
- **Its own version's docs:** the scaffold's `AGENTS.md`, the brief's links and every rule's help link name the version
  under trial (`/v/<version>/`, from alpha.5). For a pre-release that tree isn't deployed yet, so they 404: the local docs
  named in the prompt are the docs. Note any page it read from the deployed root instead.
- **Retired names:** a contract member an agent removes as it iterates is retired on its record (`[Retired("...")]`) and
  recorded with `catalog --write`; a removal left unretired fails `diff`.
- **Green without being told:** `dotnet levee check` at the end, and any suppression with its reason. From alpha.4 it
  holds the published catalog too: note whether the agent kept `catalog.json` current as its contracts changed, and
  every `diff` it recorded as breaking.
- **Convergence:** diff the agents' results. Project layout and roles, operation names, error codes, where each concern
  lives. Where they differ, which one Levee's guidance points to, and whether anything pointed at all.
- **Self-correction:** build iterations per rule; a rule an agent needed several tries to satisfy gets a better `Fix:`.
- **Rebuilt by hand:** every row above that an agent built its own way, and whether a rule could have refused it.
- **Walls:** what it couldn't do, and whether Levee lacks the shape or the agent missed it.
