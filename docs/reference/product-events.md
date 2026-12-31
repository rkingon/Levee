# Product events

<!-- generated from src/Levee/Events.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

What a drain is sent: each field of a `ProductEvent`, as `JsonLinesEventDrain` writes it (snake_cased), its type and
what it holds. [Product events](../events.md) has how they're made and drained.

## ProductEvent

One fact about the platform, as a drain receives it: an operation that committed, one that didn't, a stream opened or closed, or an event the app declared. `Source` says how sure it is: `committed` facts are read from the audit, written in the write's own transaction, so none is lost or invented, and each drain reads them from a durable cursor; `observed` ones are held in the process's memory, so what overflows is counted (an `events.dropped` event) while the process lives, and a crash loses the pending tail and its count. Redacted before it leaves the process, as the audit is: a `SecretAttribute` value is `"[secret]"`, a `PersonalAttribute` one `"[personal]"`. Delivered at least once: `EventId` is what a receiver dedupes on.

| Field | Type | What it holds |
|---|---|---|
| `event_id` | `string` | The dedupe key: a committed operation's audit id, its `n`th declared event's `{id}:{n}`; a new one for an observed fact. |
| `source` | `string` | `committed` (read from the audit: complete) or `observed` (buffered in the process: best effort). |
| `kind` | `string` | `operation`, `custom` (an event the app declared), `subscription.open`, `subscription.close`, `provider.attempt` (a vendor's send, `Provider`), `usage` (an adapter's report, `Usage`), or `events.dropped`. |
| `event` | `string` | What it's called downstream: the operation's catalog name, or the name its `ProductEventAttribute` gives it; a declared event's name; a usage report's meter. |
| `at` | `DateTimeOffset` | When: the time of a committed write's transaction, or an observed call's start. |
| `operation` | `string?` | The operation that ran (its catalog name), or that a declared event was tracked in. |
| `scope` | `string?` | The scope it ran in; null at platform scope, in no scope, at a parent's level, or before it had one. |
| `parent` | `string?` | The parent (an organization) a member's write at its level committed under, as the database pinned it and spells it; null for every other event, an observed call's included: an input's spelling of a parent isn't one its caller was held to. |
| `holder` | `string?` | The holder it ran as inside its scope (`IHeldPrincipal`), opaque as the scope is: the app's own key (`agent:42`). Null where it held none, had no scope yet, reached every holder's rows, or was written before 0.17.0. |
| `subject` | `string?` | The principal's subject: a surrogate id, never a person's name or address. |
| `subject_kind` | `string?` | `user`, `anonymous`, `system` or `operator`, as the principal declares (`Kind`). |
| `credential` | `string?` | How the principal was established (`CredentialKind`): `none`, `session`, `api_key`, `token`. A job's is its enqueuer's. |
| `entry` | `string?` | What dispatched it: `http`, `mcp`, `assistant` (Levee.Assistant's tools in a Host), `job`, `process`, `operation` (another's handler), `subscription` (a stream's handler), `check` (an access policy or admission), or `app` (the app's own code). |
| `outcome` | `string?` | `ok`, `refused` (the platform said no), `failed` (a bug, or something unavailable: the store, a vendor) or `cancelled`. |
| `error_kind` | `string?` | The error's kind, lowercase, when it didn't end `ok`. |
| `error_code` | `string?` | The error's code, when it didn't end `ok`: one the catalog declares. |
| `input` | `JsonElement?` | The operation's input, redacted. |
| `result` | `JsonElement?` | What it answered, redacted: a committed write's, or a read's. |
| `properties` | `JsonElement?` | A declared event's own members, redacted; the count of an `events.dropped`. |
| `aggregates` | `IReadOnlyList<ProductEventAggregate>` | The aggregates a committed write saved. |
| `trace_id` | `string?` |  |
| `duration_ms` | `double?` | How long an observed call took; null for a committed one, which the audit doesn't time. |
| `http` | `ProductEventHttp?` | For an operation sent over Levee's own HTTP endpoints: the route template (never its path), method and status it was answered with, and what the caller says sent it. A request that never reached the dispatcher is no product event, only telemetry. |
| `app_version` | `string?` | The release that wrote it (`AppVersion`). |
| `ui` | `ProductEventUi?` | For an operation a web sent through `Levee.Client`: the page and the element it came from, as the web says. Asserted by the client, so analytics alone: nothing authorizes, scopes or decides by it. Null when no web sent it, or what was sent wasn't well-formed. |
| `provider` | `ProductEventProvider?` | For a `provider.attempt`: a vendor's send, observed as each attempt ends, under the operation whose handler made it; or one a kept read saved. Null for every other kind. |
| `usage` | `ProductEventUsage?` | For a `usage`: what an adapter reported of a declared meter (`IUsage`), under the call it was reported in. Null for every other kind. |

## ProductEventAggregate

An aggregate a committed write saved: its table, its id, and its version as the write found it (null when the write added it) and left it (null when it removed it). Events aren't delivered in the order they committed: one aggregate's are put in order by these, each write's `VersionFrom` the `VersionTo` of the one before it.

| Field | Type | What it holds |
|---|---|---|
| `schema` | `string` | The schema of the root's table. |
| `table` | `string` | The root's table. |
| `id` | `string` | The root's key, as stored. |
| `version_from` | `long?` | Its version as the write found it; null when the write added it. |
| `version_to` | `long?` | Its version as the write left it; null when the write removed it. |

## ProductEventHttp

An operation's request: its route template (`/ops/{name}`, never the path a caller sent), method and status.

| Field | Type | What it holds |
|---|---|---|
| `route` | `string` | The route template that answered. |
| `method` | `string` | The request's method. |
| `status` | `int` | The status it was answered with. |
| `origin` | `string?` | What the caller says sent it, `assistant` where a Levee.Assistant tool did, or null. Asserted by the client, so it's analytics alone: nothing authorizes, scopes or decides by it. |

## ProductEventUi

The web, the page and the element an operation was sent from, as the web that sent it says: the same facts in every app, each a value a report groups by, never what the user sent. Asserted by the client, which may say anything, so it's analytics alone: nothing authorizes, scopes or decides by it, and what isn't well-formed is dropped, never the call's failure.

| Field | Type | What it holds |
|---|---|---|
| `route` | `string` | The route template of the web's page (`/orders/{id}`), never its path or query, which carry what the user sent. |
| `trigger_id` | `string?` | The `id` of the element that sent the request (htmx's `HX-Trigger`), when it has one. |
| `trigger_name` | `string?` | The `name` of the element that sent the request (htmx's `HX-Trigger-Name`), when it has one. |
| `web` | `string?` | The web that sent it, by its application name (`IHostEnvironment.ApplicationName`, its assembly's unless it's set: `Acme.Admin`), so an app's webs are told apart. |

## ProductEventProvider

A vendor's send, as a `provider.attempt` event records it: one attempt of it, or a send a kept read answered without making (`saved`).

| Field | Type | What it holds |
|---|---|---|
| `name` | `string` | The provider, as `[Provider]` names it. |
| `action` | `string` | The action, as `[ProviderAction]` names it. |
| `outcome` | `string` | The class of the status the attempt was answered with (`2xx`, `4xx`, `5xx`), Levee's code for how it failed unanswered (`provider.unavailable`), or `saved`. |
| `call` | `string?` | The call's id, every attempt's: a billed send's own id, as its record and the vendor's logs name it. Null for one saved. |
| `attempt` | `int?` | Which attempt of its call it was, from 1; null for one saved. |
| `status` | `int?` | The status it was answered with, when it was. |
| `connection` | `string?` | The connection its credential names; null for the provider's own. |
| `origin` | `string?` | A tenant's endpoint's origin (its scheme, host and port), never its path; null for a provider's own address. |
| `saved_from` | `string?` | For one saved, the billed send whose answer the kept read holds: that send's `Call`. |

## ProductEventUsage

A `usage` event's report: how much of which meter, in its unit.

| Field | Type | What it holds |
|---|---|---|
| `meter` | `string` | The meter, as `MeterAttribute` names it. |
| `unit` | `string` | Its unit, as declared. |
| `quantity` | `decimal` | How much was reported. |
| `record` | `Guid?` | A recorded meter's report's id, as `IUsageRecords` reads it back; null for a meter observed alone. |
