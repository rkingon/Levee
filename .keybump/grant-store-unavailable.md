---
bump: minor
---

## Upgrading
- **A grant store that doesn't answer is `store.unavailable`, no longer `provider.unavailable`:** a send whose token the
  store didn't decide or hand over in time, a refresh whose end it didn't answer, a consent whose code's spend or tokens it
  didn't keep, a pending consent's read of who consented, and a read of the consent standing. Both are transient
  (`Unavailable`); an app that read `provider.unavailable` as the vendor down sees Levee's own store apart now. A vendor that
  doesn't answer is `provider.unavailable` as before. A consent whose tokens weren't kept, the store silent once its code was
  spent, was `provider.consent_superseded`; it's `store.unavailable` (or `provider.credential_unavailable` where the key ring
  didn't seal them), and the user consents again.

## Levee.Testing
- **`GrantStoreFaults` answers as the store's:** a send it fails is `store.unavailable`.

## Levee.Web
- **A consent's callback the store didn't answer** keeps its link, as before, and says that a retry may ask to begin again
  (where the code was spent before the silence).
