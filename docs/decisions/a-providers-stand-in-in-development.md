---
status: built
release: 0.12.1
from: a trial
---

# A provider's stand-in in Development, sent a sealed credential over http

Built as the page: a stand-in for a vendor on a developer's machine is https, its certificate issued by a development CA
that the provider's own `SocketsHttpHandler` trusts, named in `appsettings.Development.json` alone
([Where it's opened](../connections.md#where-its-opened)), and a test holds the shape to a real handshake. A provider's
http base address isn't refused as the Host starts, and no Development carve-out lets a sealed credential go to one.

**Why:** a credential sent to an http stand-in takes a path production never does, and a carve-out keyed on the
environment is the one a misconfigured production falls into. Under a trusted development CA the stand-in is reached the
way the vendor is, and the setting that trusts it is read only where the environment is Development (a publish may copy
`appsettings.Development.json`; a production Host never loads it). Refusing an http address at start would
refuse a provider that sends no credential, and a credential's provider is known only as it's sent.
