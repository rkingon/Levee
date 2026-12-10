---
status: held
release: 0.12.0
from: a consumer
---

# `generate adapter` for a port that both sends and reads, or that takes a sealed credential

Held: `--acts` is one value for every method of the port, so a port with a keyed send beside a read is refused for the read,
whose message asks it to mark `[SendId]` though a read has no key. A port that takes `Sealed<TCredential>` is still given a
platform secret (`<Name>Settings.Key`) it never reads. For either, generate the adapter for a port that's all of one kind,
or write the adapter by hand (the scaffold's shape is [Vendor calls](../providers.md#testing-an-adapter)) and delete what it
doesn't use.

**Why:** what each of the vendor's actions does there is the one thing the build can't tell, so the tool asks for it.
Asking per method (`--acts Send=bykey,Find=reads`) is a flag language of its own to keep in step with the port, and
choosing the credential from the port's parameters is a second scaffold beside the one the tool tests end to end. Both are
worth doing once a port of each kind is common enough to scaffold; until then, the adapter written by hand compiles
against the same rules (LEVEE130, LEVEE037) the scaffold does.
