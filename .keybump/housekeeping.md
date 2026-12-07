---
bump: patch
---

## Docs
- **[The roadmap](docs/roadmap.md) is 0.10.0's:** 0.9.0's section leaves, each of its items a built decision, and 0.10.0
  holds what 0.9.0 left: [a billed action on a tenant's endpoint](docs/decisions/billed-actions-on-a-tenants-endpoint.md),
  [a quota counted by an input's member](docs/decisions/a-quota-counted-by-an-input-member.md) and
  [a unit on a list's numeric items](docs/decisions/a-unit-on-a-lists-items.md), each held until it's built.
- **The changelog is linked** from the README, the docs' index and the roadmap, with its earlier releases in
  `docs/changelog/`.
- **The docs name no consumer's domain:** the example port is shipping rates (`IShippingRates`), the secret input an
  identity check (`VerifyIdentity`), the derived value a campaign's estimate, and a tenant a team in `IScopedOperation`'s
  summary, a team or an account in its brief and LEVEE106's fix.
- **The brief, tightened:** needs that said one thing twice are one (a fragment, a billed call and its record, a
  credential in one header or several, a delivery kept and replayed, signing in while developing), the same shapes in
  fewer words, leaving room under its size and its index's for what's next. `[Unit]` is briefed beside the vocabulary.
