---
status: held
release: 0.0.1-alpha.6.2
from: a consumer
---

# An input the handler reads but nothing may keep: `[Secret]`, an input-only marker, or a value object that refuses to be written

Held: `[property: Secret]` on the input member is the shape, whatever the member's type. The handler reads it as it was
sent, through `LeveeClient`, HTTP, MCP or a sealed job; every schema shows it write-only; the audit, outcomes and product
events keep `[secret]`; a job carrying it is sealed; and no read answers it. A value object carried so is written by its
own converter as any other, so it needn't refuse to be written, which kept it out of the client and the queue.

Built with it: no hash Levee keeps holds a secret's digest. A key's input hash and a process step's key take each secret
as its marker, so a repeat under a key that differs only in it is the same request; a `[Cached]` read whose input holds
one is refused (LEVEE121), since its key would hold it or answer one secret's read to another's.

Declined: a rule refusing a contract's value object whose converter refuses to write. Its body is seen only where the
converter is compiled, and one that refuses on a condition or through a helper can't be told from one that writes, while
the shape fails loudly at its first send, enqueue or audit.

**Why:** an input-only marker would be `[Secret]` again under another name: a secret input is already never answered,
since a secret result is answered only by the write that makes it. The digest was the one place a secret input was kept:
a value of few possibilities (nine digits) is found from an unkeyed hash by trying each, the input's other members read
from the audit.
