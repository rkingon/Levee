---
bump: minor
---

## Levee.EntityFrameworkCore
- **`LeveeOwner.GrantParentMembershipAsync(transaction, parent, subject, role, ct)`:** a Tool imports an organization's
  members in the owner's transaction, as `GrantMembershipAsync` does a partition's: under the key its column spells, a member
  already there kept as they are, and every kept read dropped as it commits. Import its owner too.

## Docs
- **[Postgres](docs/postgres.md#setup-as-the-owner):** an adopting app's organizations' members imported by the Tool.
