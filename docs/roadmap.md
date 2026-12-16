# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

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
