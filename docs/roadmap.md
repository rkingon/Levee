# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.15.0

Hardening before a release candidate, and the docs written for who reads them: isolation that holds by construction
everywhere, what 0.14's trials and review left, and an agent's way in that grows with Levee.

- **A scope key compared exactly in every isolation,** with the upgrade that moves installed policies
  ([its decision](decisions/scope-keys-compared-exactly-in-every-isolation.md)).
- **A guest kept when the sign-in it promotes into is refused**
  ([its decision](decisions/a-guest-kept-when-its-sign-in-is-refused.md)).
- **A return address judged local as the browser reads it,** never a 500
  ([its decision](decisions/a-return-address-the-browser-reads-as-local.md)).
- **A provider id another tenant holds, answered by its own code**
  ([its decision](decisions/a-provider-id-another-tenant-holds-answered-by-its-code.md)).
- **A queue's readiness from its own status,** Oxbow answering for this replica
  ([its decision](decisions/a-queues-readiness-from-its-own-status.md)).
- **The docs written for the agent that writes the app:** for each need, the shape an agent writes and what a reviewer
  needn't check ([its decision](decisions/the-docs-written-for-the-agent-that-writes-the-app.md)).
- **The brief grown without a ceiling:** a short index read first, each need's entry fetched when reached for
  ([its decision](decisions/the-brief-grows-without-a-ceiling.md)).
- **The README and the front page say who Levee is for, and show what it holds:** built for agents, governed by
  architecture, each guarantee with how it's held ([its decision](decisions/the-docs-front-page-says-who-it-is-for.md)).
- **An Examples test's schema made as the app makes it**
  ([its decision](decisions/an-examples-test-schema-made-as-the-app-makes-it.md)).
- **An app's credentials carry its own prefix,** an API key's and a client's, each kind's declared and written into the
  database by the owner ([its decision](decisions/an-apps-credentials-carry-its-own-prefix.md)).
- **Tests split by what they need:** a unit project run before every commit that reaches no database, container, Host
  or browser, a pipeline project run in parallel on Postgres, and a browser project
  ([its decision](decisions/tests-split-by-what-they-need.md)).
- **An app's routes are its own:** every path Levee.Web maps a plain default the app moves, never a Levee-branded one, and
  every page a person reads on the way the web's own component, in its own layout ([its decision](decisions/an-apps-routes-are-its-own.md)).
- **A 0.14 session, or a sign-in 0.14 had under way, signs in again:** a web's 0.14 session and a code's flow 0.14 began
  aren't carried; the database's upgrade keeps everything a 0.14 Host finished ([its decision](decisions/a-0-14-session-signs-in-again.md)).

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
guarantees (the pipeline, scope and row-level security, audit, jobs, provider sends, health); and what's inside a
project held as the project is (its agents, its sources and destinations, each with credentials of its own).

- **A module from a package,** composed by one reference as an app's own module is: its schema installed by the owner
  after the app's migrations, its options its own on `LeveeOptions`, its Host side a package a Host references (or
  a Tool, for its owner verbs), its hooks and its jobs registered beside Levee's own, found by the ports it provides,
  and what it reaches of Levee's internals listed beside it
  ([its decision](decisions/a-module-from-a-package.md);
  [its Host side, hooks and jobs](decisions/a-modules-host-side-its-hooks-and-its-jobs.md);
  [found by what it provides](decisions/a-module-is-found-by-what-it-provides.md);
  [its reach listed](decisions/a-modules-reach-into-levee-is-listed.md)).
- **Out of core, into modules:** product events' drains, their schema and their tooling (`IEventDrain`, capture and the
  audit's events stay core's); API access as one module (keys, registered clients, their prefixes); invitations, joins
  staying in core; a vendor's deliveries; and Levee.Identity, its staff and its third-party consents riding with it.
  Each with its upgrade: table names and data kept from 0.16, and an app's old migrations still replaying.
- **Kept in core:** partition claims, part of the parents' SQL that moves a partition; feeds, declared per table in the
  app's own migrations, with little to gain as a module; quota charging, a guarantee the pipeline keeps around its cache
  and its writes; OAuth grants, mapped and sealed on the app's own rows and used as the vendor pipeline's credential;
  dev tooling, which observes every step of the pipeline.
- **Outbound webhooks:** a tenant's endpoints subscribed to the catalog's events, signed as Standard Webhooks with a
  secret that rotates, each delivery recorded in the write's own transaction and sent after it commits, retried, logged
  and replayed, a failing endpoint turned off, and a private address refused by construction.
- **Settings, flags and plans,** per tenant, a plan supplying its quotas' limits.
- **A holder below the scope:** a row held to an opaque key inside its scope (an agent's, a source's), by Postgres as
  the scope is, so sibling holders never reach each other's rows. Closed by default: an operation reaching every
  holder's rows declares it (`Holders = Any`) and manages their credentials without ever opening one, the holder sealed
  into each credential's purpose. A held read's kept answer, a write's idempotency key, its audit and the jobs it
  enqueues are each held to the holder.
- **A user's consent begun by Levee:** the authorization request (its URL, scopes, `state`, PKCE) and the callback that
  checks it, for any row's grant, a member's or the tenant's, mapped in a web or a Host part; the verifier kept with the
  grant, never in the browser.
- **A credential issued as a resource:** a key whose caller is what it was issued for (a source, an agent), held to its
  scope, its holder and its access words, so a write takes the resource from its caller, never from its input.
- **Levee.Identity's pages, the app's own components:** Login, Consent and every page the provider renders named where
  the Host composes sign-in, in its own layout, Levee keeping the handlers
  ([its decision](decisions/sign-in-pages-are-the-apps-components.md)).
- **Every route 0.17 maps at the app's path:** a module's, a consent's and a dev feature's, each a plain default the app
  moves where it composes that part, under its mount, and nothing under `/_levee/`; an app's endpoint at the very literal
  path of one Levee names refused by one check as the Host starts, a route with a parameter left to routing
  ([its decision](decisions/every-route-0-17-maps-at-the-apps-path.md);
  [one check for every route](decisions/one-check-for-every-route-levee-maps.md)).
- **Upgrading from 0.16:** every table, row and queued job kept, in the steps
  [From 0.16 to 0.17](deploying.md#from-016-to-017) orders.
