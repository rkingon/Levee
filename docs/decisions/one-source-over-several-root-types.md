---
status: built
release: 0.12.0
from: a consumer
---

# One source over several root types, for connections kept in more than one table

Built: a source connects from several roots, each named where the app composes (`o.ConnectFrom<TRoot, TKey>("<root>", ...)`,
`o.PollFrom<TRoot>("<root>", where)`), the shipped unnamed overloads unchanged for one. A webhook's route names its root
(`MapLeveeWebhook<TSource>(pattern, "<root>")`), so a Guid two tables hold is read from that root alone; a kept delivery is
processed against the root its namespace names (the table its row is), never whichever table holds its Guid now; a poll job
names its root and the namespace its fan-out listed, and reads nothing otherwise. `InboundDelivery.Root` and
`InboundPoll.Root` name it to the hook and the poll. A connection's text (its Guid), its namespace, and every 0.11.0 job, row
and route keep their shape. A held socket keeps one root.

**Why:** a consumer keeps its texting vendor's connections in an organization's table and a tenant's, each verified and
polled alike; two sources over one vendor split its cursors and its routes. Two tables may hold one Guid, and two children of
one row share it, so the root and the child become part of what names a poll, its lease and its job.

Not taken:
- **The root found by looking its Guid up in every table:** two tables may hold it; a route names its root, a delivery its
  namespace, a job its root and namespace.
- **The root named by its CLR type:** a Projection or a Host can't name a Domain type; a name given in Composition can be said
  everywhere, and a renamed class moves nothing.
- **A source's roots changed while Hosts run both configurations:** one on the older configuration leaves a delivery for a root
  it hasn't to one that has (its attempts counting), but sweeps that root's cursors; so roots change as a deploy of their own.
