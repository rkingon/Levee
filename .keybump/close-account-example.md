---
bump: patch
---

## Docs
- **"Delete my account", end to end**, in an app where each person is a tenant of one: the person's own write judges its caller
  first (`ICallerAccount.JudgeAsync`, so an assistant's or an MCP call is refused before the vendor is reached), removes what
  a vendor keeps of them, copies their phone onto a kept agreement, then ends their tenant and their account, and the
  web signs them out; the docs' example runs it against Levee.Identity, its refusal for the last owner of another tenant
  included ([An account ended by its person](docs/security.md#an-account-ended-by-its-person)).
- **What an app decides when an account ends, and what it can't have yet:** what each table keeps, why and for how long
  ([Rows when a partition ends](docs/postgres.md#rows-when-a-partition-ends)); staff deleting someone else's account,
  restoring one and a grace period, each an open decision.
- **[From 0.36 to 0.37](docs/deploying.md#from-036-to-037)**: the release's upgrade, in order.
