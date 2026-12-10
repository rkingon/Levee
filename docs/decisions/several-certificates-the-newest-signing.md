---
status: built
release: next
from: a consumer
---

# Certificate rollover: several signing and encryption certificates

Built: `Identity:Signing` and `Identity:Encryption` take one certificate (`:Path`) and several beside it (`:0:Path`,
`:1:Path`): the newest signs and encrypts, every one configured validates and decrypts. A configuration where an older
certificate outlives, or expires with, a newer one it overlaps, staged ahead or valid now, refuses to start, naming both.

**Why:** with one certificate, replacing it invalidated every token it issued at once. OpenIddict signs with the valid
certificate that expires last, and of two that expire together with whichever it was given first; held to be the one
valid from last, and the only one expiring that late, at every moment still to come, "the newest signs" is what the
configuration says, through a staged replacement's start too.
