---
bump: minor
---

## Levee
- **`IAdmission.ListsAsync` and `ListingContext`:** an admission leaves out of a listing (`GET /ops`, MCP's
  `tools/list`) what it would refuse the caller whatever the input (a suspended tenant's key, an operator no longer
  kept). Asked once per listing with every operation the policy listed, all admissions in one read-only unit of work at
  the caller's own scope, so a long catalog is one transaction; nothing opens where no admission answers. It only hides:
  a call is judged as before ([decision](docs/decisions/a-catalog-listed-through-the-apps-admission.md)).

## Levee.Mcp
- **`tools/list` asks the caller where only an admission answers listing**, and answers `cacheScope: private`, as it
  does where the policy answers it.

## Docs
- [What a caller is shown](docs/security.md#through-the-apps-admissions) has an admission's listing; the operator
  admission in [Postgres](docs/postgres.md) answers it.
