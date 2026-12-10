---
bump: patch
---

## Docs
- **A member a webhook's payload may leave out has a default** (`string? Phone = null`); without one the delivery is
  rejected `inbound.unreadable` though answered 2xx, so a test asserts how it ended
  ([decision](docs/decisions/a-member-a-webhooks-payload-may-leave-out.md)).
