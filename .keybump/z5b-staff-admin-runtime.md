---
bump: major
---

## Upgrading
- **Staff's admin over what runs needs the owner's three steps before 0.18 Hosts start:** the app's migration
  (`UpgradeLeveeSchema()`, which replaces the job-end functions so an end Oxbow decided waits on a staff retry),
  `LeveeSchema.Modules(LeveeComposition.Modules)` (inbound's schema 3, webhooks' 3, events' 2: each adds staff's
  functions, and a Host composing a module older than its package refuses to start, as it always has), then what
  `dotnet levee db grants <app_role> --jobs-role <jobs_role>` prints (the queue's staff functions; until it's run, the
  queue's admin operations are refused with that fix). Nothing an app wrote changes meaning. The app's runtime role now
  reaches staff's admin functions, each refusing any transaction but the platform's marked by Levee's admin operations.
- **A job enqueued from 0.18 keeps what it runs (`levee:operation`) and, where it declares a discard, the attempts its
  discard waits for (`levee:attempts`) in its metadata:** staff see a sealed job by name, and a retry that would only
  discard it is refused. A job queued earlier is shown and judged by what its envelope says; a sealed one's says nothing, so once Oxbow ended it staff don't run it again.
- **To give staff the jobs and audit operations, reference `Levee.Admin` from the project that declares the app's
  context;** the inbound, webhooks and drains operations come with those modules wherever they're composed. Each is the
  platform's staff's alone (an app's policy keeps its veto in an arm above `_ when request.ModuleGranted => null`), and each
  change (a retry, a cancel, a replay) needs the app's approval of that very call (`IApprovals`, Levee.Identity's for staff).

## Levee
- **Staff administer what runs, from any MCP client or `/ops`:** `levee.jobs.list`, `.inspect`, `.retry`, `.cancel`;
  `levee.inbound.list`, `.replay`; `levee.webhooks.list`, `.replay`; `levee.audit.query`; `levee.events.drains`,
  `.rejected`, `.replay` — the platform's staff's alone, read under `levee.<set>.read` and changed under
  `levee.<set>.write`, each change a call a person approves. Every tenant's jobs by what they run, who enqueued them and
  how each attempt ended (never their arguments or an error's words), one retried or cancelled as the very execution staff
  saw; a vendor's deliveries with their binding, replayed by their source within its window; a tenant's outbound
  deliveries by their endpoint's origin, replayed named with their tenant; the audit one scope's, parent's or the
  platform's records a window and a page at a time, with the events each tracked; each drain's place, what it rejected
  and a rejection asked again. A retried job or a replayed delivery runs as whoever enqueued or sent it, never as staff.

## Levee.Admin
- **New: staff's admin over what runs, a module of Levee's own** (jobs and the audit), composed by referencing it from the
  project that declares the app's context; a Host without Levee's jobs or its store answers its operations with the fix. Inbound
  deliveries', webhooks' and drains' admin come with their own modules. Its contracts are `Levee.Admin.Contracts`, which a
  client or a web references alone.

## Levee.Analyzers
- **LEVEE004 refuses SQL that sets `levee.admin` or calls staff's admin functions (`levee_*admin_*`)**, at any table
  prefix: Levee's admin operations' alone.

## Docs
- Jobs, inbound, webhooks, events and security say what staff reach, and how it's held.
