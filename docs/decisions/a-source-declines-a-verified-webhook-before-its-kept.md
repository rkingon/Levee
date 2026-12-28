---
status: built
release: 0.27.0
from: a consumer
---

# A source declines a verified webhook before it's kept

Built: a webhook's source that also implements `IInboundFilter<TRecord>` is asked, once a delivery verifies and before
anything of it is kept, `KeepsAsync(record, arrival, ct)`. False is answered 2xx and keeps no row, no dedupe marker and no
job, counted `declined` on `levee.inbound.deliveries`. The filter reads through `arrival.ReadAsync`, a read sent as the
connection and held where its deliveries are bound, and nothing it runs writes, enqueues, opens a stream, reaches a vendor
(a billed read included) or reports usage, at any depth and past its timeout. It runs detached in a scope of its own for at
most `InboundOptions.FilterTimeout` (a second by default, at most 5), with at most 16 of a source's filters and their reads
running at once. A timeout, a throw, a failed or unfinished read, a body that doesn't read as the record, or a full bound
keeps the delivery, logged by source, why and the exception's type, and counted on `levee.inbound.unfiltered` by
`levee.inbound.reason`. Webhooks only: polls and held sockets are never filtered.

**Why:** a vendor whose webhooks are account-wide (an SMS vendor posting every number's texts to each profile's endpoint)
cost the app a stored row, a job and a queue round-trip for each delivery that wasn't its own, since relevance was decided
only inside processing. The shape follows from what the check must not do:

- **An interface the source also implements**, as `IInboundSource` extends `IInboundHook`, not a default method answering
  true: opting in is a type test, so a source without it neither reads the record nor waits. Named a filter, apart from
  `IAdmission`, which admits an operation; `KeepsAsync` says what true means, in the inbox's own word.
- **An `InboundArrival`, as a poll gets an `InboundPoll`**: the connection as bound (`Binding`, `Partition`, `Root`), the
  envelope, and one way to read. The app's SQL isn't reachable outside an operation and its tables are isolated by scope,
  so the lookup is an operation sent as the connection's caller, as a hook's read is, with no receipt or steps, since
  nothing is kept yet to hold them.
- **Read-only by where it runs, not by who sends**: the restriction flows with the filter's own execution, so a read sent as
  another principal, from an admission, or from a task left running after the timeout reads only too, and a refusal the
  filter catches still keeps the delivery. A billed read is refused although its operation is a read: its record is a write
  of Levee's, for a delivery that may not be kept. A `[Cached]` read answers from the cache but never fills it, so a lookup
  that failed below a successful answer can't decline the next delivery.
- **Open on every failure, bounded on time and count**: the story's rule is never to drop what the app may need. The bound
  counts a lookup that outlived its timeout until it actually ends, so a filter that blocks holds a fixed share of the
  pool, not all of it.
- **A counter of its own for what wasn't decided**: a delivery kept without a decision is still answered and counted
  `accepted` or `duplicate`, so the fail-opens are a second series, by why, rather than outcomes that would split the
  answered ones.
