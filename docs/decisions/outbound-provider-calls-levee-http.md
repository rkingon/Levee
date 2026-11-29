---
status: built
release: 0.0.1-alpha.4
from: the maintainer
---

# Outbound provider calls, `Levee.Http`

Built from .NET's own pieces: a typed client per provider through `IHttpClientFactory`, its base address and
authentication (a `DelegatingHandler`, run per attempt) configured once; `Microsoft.Extensions.Http.Resilience` for the
total timeout, the retries and each attempt's timeout; answers read into System.Text.Json records with required members
and nullability enforced, so the record is its schema, and the adapter maps it into the app's own type. Each action
declares what it does at the vendor (`Acts.Reads`, `Acts.Idempotently`, `Acts.ByKey`), held by LEVEE023. See
[providers.md](../providers.md).

**Why:** Every app calls vendors, and each wrote its own client: its own retries, logging and failure mapping (planned
by the maintainer, asked by app B, hardened by the alpha.4 audit). How an action repeats is the vendor's contract,
declared once on the typed client's action, and the method that sends is the action it sends as (the compiler names it,
`[CallerMemberName]`), so no call restates it. Each kind is harmless to send again, and there is no fourth: holding a
non-repeatable action to one send needed every at-least-once runner (Levee's retries, a job's, a process's next run, a
parent's retried run, a crash) to cooperate, and each audit round found another that didn't, so the language narrowed
instead. A repeatable change (a delete by id) is still a change, so only a read is sent outside an operation declaring
`External`. Every action is retried, a keyed one with its one key, held there by the last handler on every attempt,
since a key a handler changed is a new act. The total timeout is the call's one deadline: the client's own timer is off.
An attempt is told around every handler of the provider's, its authentication included; what it's told by is read inside
what's told. A signed number or an enum isn't invariant text: Swedish writes −5 with U+2212. A rate limit's
`Retry-After` is carried, not waited inside the call, so a job comes back then, and another resilience handler
(`ConfigureHttpClientDefaults`, Aspire's defaults) is taken out, since it would wait it out and spend the total timeout
on retries of its own. A member a vendor adds is skipped, since what's needed stays held to the record.

A request goes only to its provider's origin, held on the address as resolved and again at the last handler on every
attempt, and .NET's own primary handler follows no redirect, which would carry the body and every header but
`Authorization` (a vendor's API key) wherever the vendor pointed. No body is logged, at any level: a redactor fails open
wherever its walk can't model a shape (an `object` member, a discriminator), so diagnostics carry an exchange's shape
alone, and the factory's own request logs, which write each address whole, are off. A vendor's body is a record class
written as an object, by one predicate compiled into LEVEE023 and the client, each handing it the same facts of the
type; whatever reading one throws is an answer not read, its message never logged. The `provider.*` codes are
`LeveeErrors`, so an operation declares nothing that says its port is a vendor. One rule, LEVEE023, held by type:
nothing that sends HTTP held or used outside a typed client; a send only from a declared action; a keyed request written
in the send, its key one language judged by one walk (a tree of `+` and interpolation over constants and stored values
of the action's parameters, each part text the culture can't change), held by its shape rather than by following values,
since a rule that follows them, or judges a node by its result's type, missed another way each round (a local, a
compound assignment, an alias, a hole's operands, a computed getter); bodies the vendor's records. LEVEE002 holds the
package, and no rule is needed against a vendor's types past its adapter, which LEVEE002 already holds. App B's request
for the current operation inside `HttpClient` handlers is answered by linking each call and attempt to it in the
provider client, from an accessor the dispatcher sets around the handler that's internal to Levee: a public one would
let application code read context the operation was never given.
