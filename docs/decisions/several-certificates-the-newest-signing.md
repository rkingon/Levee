---
status: built
release: 0.12.0
from: a consumer
---

# Certificate rollover: several signing and encryption certificates

Built: `Identity:Signing` and `Identity:Encryption` take one certificate (`:Path`) and several beside it (`:0:Path`,
`:1:Path`): the newest signs and encrypts, every one configured validates and decrypts. A certificate not yet valid
refuses to start, naming it; an older one that outlives, or expires with, the newest refuses to start, naming both; an
older one already expired is tolerated, since the newest outlives it and it's never the one in use.

**Why:** with one certificate, replacing it invalidated every token it issued at once. OpenIddict signs with the valid
certificate that expires last, and of two that expire together with whichever it was given first; held to be the newest,
and the only one expiring that late, "the newest signs" is what the configuration says. A replacement staged ahead isn't
held: OpenIddict orders its certificates once, as it starts, so a Host started before the replacement's `NotBefore` keeps
signing with the old one past it, and holding the staged one to a later choice would mean reordering OpenIddict's
credentials as time passes. Added once it's valid, a restart or deploy is what moves signing to it.
