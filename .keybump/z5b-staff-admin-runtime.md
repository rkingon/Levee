---
bump: minor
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
  discard it is refused. A job queued earlier is shown and judged by what its envelope says, a sealed one's by nothing.

## Levee
- **Staff administer what runs:** every tenant's jobs listed and inspected by what they run, who enqueued them and how each
  attempt ended (never their arguments or an error's words), one retried or cancelled as the very execution staff saw;
  a vendor's received deliveries listed with their binding and replayed by their source within its window; a tenant's
  outbound webhook deliveries listed by their endpoint's origin and replayed named with their tenant; the audit read one
  scope's, parent's or the platform's records a window and a page at a time, with the events each tracked; each drain's
  place, what it rejected and a rejection asked again. A retried job or a replayed delivery runs as whoever enqueued or
  sent it, never as staff.

## Levee.Analyzers
- **LEVEE004 refuses SQL that sets `levee.admin` or calls staff's admin functions (`levee_*admin_*`)**, at any table
  prefix: Levee's admin operations' alone.

## Docs
- Jobs, inbound, webhooks, events and security say what staff reach, and how it's held.
