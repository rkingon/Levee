---
bump: patch
---

## Docs
- **Revoking, and what's immediate:** a member removed and a key revoked stop at once; a refresh token revoked ends its
  session or device at its next use; an access token is inactive at introspection at once and lives out its lifetime at the
  Host ([Sign-in](docs/sign-in.md#revoking-and-whats-immediate), [decision](docs/decisions/revoking-and-whats-immediate.md)).
