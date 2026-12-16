---
status: built
release: 0.17.0
from: the maintainer
---

# Product events' drains as a module of Levee's own

Built ([Product events](../events.md)): the drains move out of Levee's core into the events module, `Levee.Events`, the first
feature of Levee's extracted onto [the module system](a-module-from-a-package.md). The app references it from the project that
declares its context and declares its drains where it composes its operations,
`AddLeveeOperations(configuration, o => o.Events(e => e.Drain(name, from, create, d => ...)))`. Each drain's committed side is
still an Oxbow periodic job, `levee-events:{name}`, its kind and its lock 0.16.0's, scheduled where a process adds Levee's jobs
and works a queue; its observed side runs in every process composing it. Its tables (each drain's cursor, its rejections, the
owner's replay of them) are the module's schema, kept as core made them and taken over, rows and all, by the owner's
`LeveeSchema.Modules`; a drain in the middle of a pass carries on where it was.

The module contract gains a module's table grants: a module declares the tables a drain's role reaches and what it may do on
each (the cursor: select, insert, update; the rejections: select, insert), recorded at its install (`levee_module_table`).
`LeveeSchema.DrainGrants` grants from those records after its reset, and holds the role's effective privileges, through any
grant, PUBLIC's and a column's included, to the same records: an update of a rejection reached any way refuses it. Until the
module is installed over 0.16.0's tables, `DrainGrants` refuses a role that reaches them, before it changes anything.

What stays in core: `IEventDrain` and the events' types (an app's code uses them), event capture and the observed buffer the
dispatcher writes to, the audit and its events column, `LeveeSchema.DrainGrants` (it grants core's audit) and
`LeveeSchema.ReplayRejected` (an owner's entry point an app's migration may call, which keeps a request where an installation
keeps rejections from before the module, and asks nothing where it keeps none). `LEVEE119`, the generator's `LeveeEvent` and the
catalog's events stay in Levee.Analyzers and the CLI. `Levee.S3` stays a package of its own that knows nothing of the module: a
drain the module sends to. `dotnet levee dev` makes the drains' role for an app whose Hosts reference the module, as MSBuild
evaluates their references and what they reference.

Not taken:
- **`IOxbowBuilder.AddLeveeEvents` kept beside `o.Events(...)`:** two shapes for one thing; a forwarder would have to live in the
  module's package anyway, so an app changes its reference either way.
- **The drains' tables left in core's schema:** every app would keep them, drains or not; a module's schema installs where it's
  composed.
- **The drain's table grants named in core's `DrainGrants`:** the grants and the allow-list would repeat the module's tables,
  and the next module a drain reads would edit core.
- **A module's table grants for the runtime role:** it reaches a module's table through Levee's isolation policies, which its
  grants and the isolation check already judge.
- **`Levee.S3` folded into the module:** it would bring the AWS SDK to every app that drains.
- **The replay's request table made by `ReplayRejected` wherever it's missing:** it would install a module's table for an app
  that doesn't compose it.

**Why:** an app that drains nothing kept the drains' tables, services and options in Levee's core. Moving them proves the module
system on a feature with background work, an upgrade with data in flight, and a role of its own whose grants were core's.
