# Why Levee

Levee is opinionated on purpose. It makes the architecture decisions for you, enforces them in the build and the
database, and leaves you the product.

Every team building a platform ends up deciding the same things: where authorization lives, how a retried write doesn't
write twice, what a job commits with, how tenants are kept apart, what the audit holds. Every agent in every repo decides
them again, differently each time. Levee decides them once, so an app on it starts with them made and the guardrails on,
and an agent that has never seen the codebase writes the shape the build expects, because the build tells it.

## The decisions Levee makes

- **One pipeline.** Every call, from every client and every job a handler enqueues, is a declared operation through one dispatcher:
  authorize, scope, open the unit of work, run the handler, audit, commit. ([Operations & the pipeline](operations.md))
- **Roles, enforced.** Each project declares its DDD role; the build checks its references and its code against it.
  ([The shape of an app](shape.md))
- **Aggregates with child rows.** An aggregate is a root and its child rows, each in a table of its own, changed only
  through the root and versioned as one. ([Aggregates](aggregates.md))
- **Postgres and row-level security.** One transaction per operation, read-only unless it declares a write, held to its
  scope by the database. ([Postgres & RLS](postgres.md))
- **An audit on every write,** in the operation's own transaction, append-only, with secrets and personal data redacted.
  ([Postgres & RLS](postgres.md#per-operation))
- **Jobs are operations.** A handler enqueues an operation with `IJobs`, in its own transaction, and it runs later
  through the same pipeline.
  ([Jobs & processes](jobs.md))
- **Vendors behind ports.** An adapter calls a vendor through a typed client whose every action is safe to send again.
  ([Vendor calls](providers.md))
- **Failures are values.** A handler returns a declared error; a throw is a bug, answered `internal`.
  ([Failures](failures.md))
- **The catalog is the API.** HTTP and MCP are generated from the operations, with no logic of their own; a public API is
  the app's own, sent through the same dispatcher. ([Clients, catalog & MCP](clients.md))
- **The build is the instructions.** Every rule says what's wrong, then `Fix:` and the shape to write.
  ([Rules](rules.md))

## Where you decide

Where a choice is legitimately the app's, there's one hook for it, and it's the one place you make it:

- **Who may do what:** an `IAccessPolicy`, asked once per call before the unit of work opens, and an `IAdmission` for a
  check that needs the transaction (a membership row).
- **Who the caller is:** the Host turns credentials into a `Principal` (`MapLeveeOperations(http => ...)`), and a job's
  subject back into one (`IJobPrincipals`).
- **Which adapter serves a port:** a setting names it (`[Port(SelectedBy = "...")]`), never inferred.
- **Your public API:** a `Projection` project, with the routes and versions you design, mapped onto operations.
- **Your domain:** the aggregates, their invariants, the operations and their errors. Levee enforces DDD's structure,
  not good modeling: no analyzer can tell you where an aggregate's boundary belongs.

Anything else that looks like a choice was made on purpose, and [Why doesn't Levee…?](https://rkingon.github.io/Levee/decisions/why-not/)
says why. What it costs at run time is in [the benchmarks](benchmarks.md).
