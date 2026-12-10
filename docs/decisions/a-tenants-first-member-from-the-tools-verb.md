---
status: built
release: next
from: a trial
---

# A Tool verb giving a seeded tenant its first member, written by `dotnet levee new --tool`

Built in the docs: [Postgres & RLS](../postgres.md#setup-as-the-owner) shows the docs' Tool's compiled `first-member`
verb, `LeveeOwner.GrantMembershipAsync` in the owner's own transaction, run in development with `dotnet levee dev tool --
first-member <tenant> <subject>`. The scaffold's Tool doesn't write it.

**Why:** the shape was named and never shown, so it was invented; which tenants the platform seeds, and who owns them, is
the app's, so a scaffolded verb would be one more thing an app deletes. An app whose people found their own tenants
never needs it.
