---
bump: patch
---

## Repository
- **A provider test hears only its own trace's spans:** the provider and vendor-trace tests that listened to every span
  of Levee's (and asserted one by name) took a span of another test running at once; each now holds to its own root's
  trace, as `Traced` does, so `Levee.Tests` no longer fails now and then on a span that isn't its own.
