---
status: built
release: 0.15.0
from: a trial
---

# A provider id another tenant holds, answered by its own code

Built: in the Examples, `sign_on.configure` declares `sign_on.provider_taken` and answers it where another tenant's
provider already holds the id the write names, as `sign_on.verify_domain` answers `sign_on.domain_taken`. That row is one
this tenant can't read, so the table's key judges it: the repository writes a new provider at once, through `IFlush`, and
answers whether `PK_sign_on_providers` refused it; the operation fails and nothing it wrote commits. Any other key taken
is still Levee's generic `conflict`. A provider is found in turn with the tenant's other configurings of the same id (a
lock on the tenant and the id until the write's transaction ends), so two first configurings at once in one tenant make one row,
the second updating it or answered `sign_on.issuer_changed`, never told the id is taken. The refused owner configures
under an id of their own. [Its client secret](../sign-in.md#its-client-secret) shows it.

**Why:** a generic conflict tells the person nothing they can act on, and an agent copying the example learns to leave it that way.
