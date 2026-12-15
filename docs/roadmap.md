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

## 0.17.0

- **Levee.Identity's pages, the app's own components:** Login, Consent and every page the provider renders named where
  the Host composes sign-in, in its own layout, Levee keeping the handlers
  ([its decision](decisions/an-identity-page-the-apps-own-component.md)).
