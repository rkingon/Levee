# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.14.0

Whether a Host is ready and what it's doing, and what 0.13's releases left open: rules that refuse what can't work and
leave alone what does, and a stall no one sees.

- **A Host's health, and what it measures:** liveness, readiness, and the measures an operator watches
  ([its decision](decisions/a-hosts-health-and-its-measures.md)).
- **A module of the app's own:** a part of an app composed as one, its operations, tables, Host part, policy grants,
  start checks and brief entries, a web sending its operations as the app's, so what Levee doesn't first-party an app
  builds without waiting ([its decision](decisions/a-module-of-the-apps-own.md)).
- **Sign-in's seams a module builds on:** external schemes an app supplies as it runs and whom each vouches for
  ([its decision](decisions/an-apps-external-schemes-supplied-as-it-runs.md)), an address routed to its sign-in method
  ([its decision](decisions/an-address-routed-to-its-sign-in-method.md)), and a first sign-in by a login the app
  provisions ([its decision](decisions/a-first-sign-in-by-a-login-the-app-provisions.md)).

- **Guests declared whose mapping can never make a guest, refused however the mapping is shared:** LEVEE178 judged by
  what the mapping can return ([its decision](decisions/guests-mapped-to-no-record-refused-whatever-the-fixture.md)).
- **A Host's delegate record judged by its mapping, at build,** where the start refuses a Host that makes its delegates
  itself ([its decision](decisions/a-delegate-record-judged-by-the-mapping.md)).
- **A kept read's fill and a migration never wait on each other forever:** Levee's lock waits bounded
  ([its decision](decisions/a-fill-and-a-migration-never-wait-on-each-other.md)).
- **A rendered region refreshed on purpose:** a Levee-owned event for `HxRegion Rendered`
  ([its decision](decisions/a-rendered-region-refreshed-on-purpose.md)).
