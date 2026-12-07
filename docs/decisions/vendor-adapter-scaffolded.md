---
status: built
release: 0.0.1-alpha.5
from: the maintainer
---

# A vendor's adapter, scaffolded (`dotnet levee generate adapter`)

`dotnet levee generate adapter` writes what every app that calls a vendor writes (a typed provider client, the port's
adapter mapping the vendor's records into the app's types, its setup, a selection, and a test over a fake of the wire)
from the port's own build, its signatures read as metadata as `catalog` reads operations, so the adapter implements what
the port declares, not a guess at it. The setup is a method Levee marks (`[AdapterSetup]`, held by LEVEE118) that the
adapter's generated registration calls wherever the app composes.

**Why:** Planned since alpha.2, and taken from the integration [providers.md](../providers.md) documents and
`tests/Fixtures/Sample` runs (Lingo). What's written builds, and each test holds the port's answer to a value it leaves
unwritten, so it's red until that value is written and the adapter maps the vendor's answer to it: a mapping that merely
succeeds doesn't pass. It asks up front for the one thing the port can't tell, what an action does at the vendor
(`--acts`), and scaffolds reads alone: an action that acts is sent only from an External operation's handler, and a test
of the adapter alone ran in none until `AdapterOperation.Enter()` ([which 0.9.0 scaffolds](scaffolding-adapters-whose-actions-act.md)). It previews the diff until
`--write`, since it edits the app's own files (a project, `appsettings.json`) as well as writing its own; a rerun never
overwrites, an edited file keeps its line breaks, and a file that changed after it was read is written over by nothing.
A file of the vendor's name is held to being the vendor's adapter of the port, so a second port's run doesn't take the
first's for its own. A destination it can't choose, or a port it can't scaffold buildable, is named before anything is
written. The port's setting is added only where nothing of it is there (in any case, any form) and the Host wouldn't
start without it.

It found that a Host that composes itself, every `new` scaffold, had nowhere to register a provider's typed client: a
Host calls nothing of an adapter's (LEVEE013), and the extension Composition calls needs a Composition. An exemption in
LEVEE013 for a call shaped like a registration was tried and dropped, since the shape admits startup work too; the
marked setup method means no Host or Composition is edited. What's left is listed, and each needs the vendor's
documentation or the product: the vendor's requests and records, the mapping, its authentication when it isn't a bearer
key, the deployment's settings, whether it bills, and the test's arguments, answer and expected value.
