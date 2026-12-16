---
status: built
release: 0.17.0
from: a trial
---

# Levee.Inbound brings its args protector's package

Built ([A vendor's deliveries](../inbound.md#you-write)): `Levee.Inbound` references `Oxbow.DataProtection`, at the version of
Oxbow it takes, so the app pins and references nothing for it; the start check and its run-time twin name
`AddArgsEncryption(...)` alone. "You write" lists, with why, what a source still takes of the app: the source in a
Projection (it sees Contracts alone and writes through the pipeline), its registration in the Composition, which references
that Projection, and its route in each Host that maps it, and `.AddArgsEncryption(...)` over the key ring every node shares.
Supersedes the package lines of [a sealed source names the package that seals it](a-sealed-source-names-the-package-that-seals-it.md).

Not taken:
- **`AddArgsEncryption` composed by the inbound module's jobs:** Oxbow's queue resolves the protector as it starts, which
  needs the app's key ring (`AddDataProtection()`); every process composes the module through its Adapter reference, a worker
  with no source and no key ring among them, and the module can't tell, as Levee's jobs are added, whether a source is
  registered before or after.
- **The source allowed outside a Projection, or a Projection made by the module:** where a source lives is the app's shape;
  in a Projection it sees Contracts alone, never the app's data or adapters.

**Why:** a trial composing Levee.Inbound wrote a package version pinned to one Levee chooses, a reference, the protector's
call, a Projection project and the Composition's reference to it; only the first two were Levee's to choose.
