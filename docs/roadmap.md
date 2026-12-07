# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.10.0

What 0.9.0 left, each held until it's built.

- **A billed action on a tenant's endpoint.** An endpoint provider refuses `Billed = true`, since a billed send's record
  names no endpoint's origin. The record names the origin, as `provider.attempt` does, so a tenant's endpoint the
  platform pays for is reconciled as a vendor is ([its decision](decisions/billed-actions-on-a-tenants-endpoint.md)).
- **A quota counted by an input's member.** Sign-ups per address: `[Quota]` counts by the subject or the scope. A quota
  counted by a member of the input, kept under a keyed digest of its value, never the value
  ([its decision](decisions/a-quota-counted-by-an-input-member.md)).
- **A unit on a list's numeric items.** `[property: Unit("USD")]` on an `IReadOnlyList<decimal>`, published on its
  items and held by `levee diff` as a member's is ([its decision](decisions/a-unit-on-a-lists-items.md)).
