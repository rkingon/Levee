# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.18.0

- **The scope's policy read once a statement:** the installers and the upgrade write the read-once form, which 0.17.2's
  readers recognise. Gated on 0.17.2 Hosts deployed everywhere first, the oldest Host it starts beside set by a trial of
  the published Hosts against a database the 0.18 Tool switched
  ([its decision](decisions/the-scope-policy-read-once-a-statement.md)).
- **A consent's form, begin and callback mapped by one call,** the form a page the app can replace
  ([its decision](decisions/a-consent-mapped-by-one-call.md)).
- **Third-party clients taken with fewer pieces:** defaults for what's configuration, the delegate record and each
  word's line kept the app's ([its decision](decisions/third-party-clients-with-fewer-pieces.md)).
- **A module's Host side activated by composing it,** decided with its grants
  ([its decision](decisions/a-module-composed-by-its-references.md)).
