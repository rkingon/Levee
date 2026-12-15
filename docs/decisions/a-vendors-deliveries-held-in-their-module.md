---
status: built
release: next
from: an audit
---

# A vendor's deliveries held in their module, found by what it provides

Built: the inbound module declares `Provides = [typeof(IInboundDeliveries)]`, and a Host with a source asks for a provider
of it, not a module named `inbound`; core keeps no spelling of the name (the Host side names its module as the API access
one does, held by the inventory test). `UncomposedInboundDeliveries` stands beside its port with its own message. What only
the module reads moved into it: the two-stage connection reader (a held root found reaching every holder, then opened
holding its row's), the roots' store and its proof cache, the socket's claim and hold (core's `InboundSocket` reaches its
hold through a per-hold port), the poll's root lookup, the fakes' scheduling predicates, and every message only the module
or its Host side raises. The binding a delivery holds its caller to (G8) and the testing driver (G26) stay core's. The
isolation proof is `TableIsolation`, named for what it proves: plans, sealed rows and the unit of work use it too.

Levee's upkeep queue is a jobs capability: a module tells Oxbow's options the queues its long holders occupy and the queue
worked wherever they are (`IHeldQueues`), and Levee's sweeps, the inbox's settling and the webhooks' sending all go on the
first worked queue no holder occupies. `LeveeJobs` no longer knows a socket.

A held root's locking read holds its table against a policy change and proves it afresh before it locks the row, as its
children's does, so a holder moved to another column between the proof and the lock is what's read.

A webhook route the operations' `POST {name}` ties with, as routing chooses, refuses the Host's start, naming both fixes,
once every endpoint is mapped: the same order, a host both answer (or neither restricted), and after every group the same
segments, a parameter tying with another of its precedence (constrained or not) unless their values can't meet (a
number, a Guid, a bool).

**Why:** a name was a spelling core and the module had to agree on, and core carried the module's reader, bookkeeping and
messages it never ran. The webhooks' sender took the first queue by name, which a held socket's holders could occupy for
their term. The root's proof could expire between being read and its row being locked. A webhook beneath the operations
was refused only by the request that met both routes.

**Not taken:** a map-time check of a webhook's pattern against `o.Paths.Operations` (it refuses a deeper route that
coexists and misses a webhook mapped in a group); a check that ignores whether the operations are mapped (a webhook-only
Host would be refused for nothing); collecting held queues from registered instances (a source registered after the jobs
would be missed); a schema version bump (no new object a Host requires).
