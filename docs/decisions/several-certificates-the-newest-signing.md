---
status: built
release: next
from: a consumer
---

# Certificate rollover: several signing and encryption certificates

Built: `Identity:Signing` and `Identity:Encryption` take one certificate (`:Path`) and several beside it (`:0:Path`,
`:1:Path`): the newest signs and encrypts, every one configured validates and decrypts. A configuration whose newest
certificate an older one outlives refuses to start, naming both.

**Why:** with one certificate, replacing it invalidated every token it issued at once. OpenIddict signs with the valid
certificate that expires last; held to be the one issued last too, "the newest signs" is what the configuration says.
