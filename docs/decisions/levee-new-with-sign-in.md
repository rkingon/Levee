---
status: held
release: 0.13.1
from: a trial
---

# `dotnet levee new` that scaffolds sign-in with Levee.Identity

Held: the scaffold signs no one in but Development's stand-in, and sign-in's [seven steps from the
scaffold](../sign-in.md#from-the-scaffold) are the move to Levee.Identity, each building and its tests passing: what
sign-in sends and its tests before the Host names it, the tests' store before the Host reads it. What's held,
together: `levee new --sign-in`, the Host, Composition's records, the policy, the Tool, the fixture, and the webs signing
in through the Host (`AddLeveeSignIn`, the web's client in the Tool). Slotted into 0.10.0, which didn't take it.

**Why:** a sign-in scaffold that leaves its webs on the stand-in, which a sign-in Host drops, would be a broken half; the
whole shape is a release's work.
