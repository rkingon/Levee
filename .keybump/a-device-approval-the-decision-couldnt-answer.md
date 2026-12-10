---
bump: patch
---

## Levee.Identity
- **A device the person allows while the sign-in decision can't answer stays pending,** the page saying to try again,
  instead of being denied for good: the same `temporarily_unavailable` the token endpoint answers, on the approval page.

## Docs
- **[Sign-in](docs/sign-in.md#a-device):** a decision that can't answer denies no device.
