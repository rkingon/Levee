# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.16.0

What an agent built, seen and run on a developer's machine: local development stands in for everything outside the
app's own process and its database (Postgres stays real), and every view of the app an agent reads from the CLI, a
person reads in one page.

- **A trace of each call:** who called, each step (authorize, scope, the SQL as the app's role, audit, enqueue,
  commit), what it queued and how it ended, a refusal with its rule and `Fix:`; never its input or a literal.
- **A provider's dev choice, declared:** a stand-in by default, or the vendor's sandbox, a local emulator, the real
  vendor with its reason, off (an outage drill) or dropped (fire and forget); record and replay; per-run overrides.
- **A dev inbox:** every delivery (email, SMS, push, webhook) captured, sign-in codes read on request, and a vendor's
  webhook replayed signed as the vendor signs it.
- **A dev identity provider:** sign in through any scheme, a tenant's own single sign-on included, as anyone, with the
  real callback, provisioning and admission running.
- **The queue in dev:** what's stuck, what failed, its attempts linked to the call that queued them, and a retry or a
  rescue.
- **The architecture drawn from the build:** `levee diagram` (Mermaid, C4), what it can't prove shown as unknown, and
  what a change does to it as a pull request's comment.
- **A dev page** reading what the CLI reads: traces, inbox, jobs, catalog, diagram and a playground.
- **Load measured:** a pool and PgBouncer, row-level security over tenants, sustained writes, a hot tenant and sign-in
  bursts; and sessions that reach Postgres itself behind a transaction pooler.

## 0.17.0

The age of the module: what an app opts into comes as a module, composed by one reference, and Levee's core keeps the
guarantees (the pipeline, scope and row-level security, audit, jobs, provider sends, health).

- **A module from a package,** composed by one reference as an app's own module is.
- **Outbound webhooks:** a tenant's endpoints subscribed to the catalog's events, signed as Standard Webhooks with a
  secret that rotates, sent from the write's own transaction, retried, logged and replayed, a failing endpoint turned
  off, and a private address refused by construction.
- **Settings, flags and plans,** per tenant.
- **Out of core, into modules:** a vendor's deliveries, API access (keys, registered clients, their prefixes),
  invitations and product events, each with its upgrade.
- **Levee.Identity's pages, the app's own components:** Login, Consent and every page the provider renders named where
  the Host composes sign-in, in its own layout, Levee keeping the handlers
  ([its decision](decisions/an-identity-page-the-apps-own-component.md)).
