---
status: built
release: 0.0.1-alpha.4.1
from: a trial
---

# A send the vendor bills for (`Billed = true`)

Declared on the action, by what it does and that it's billed: Levee sends a billed action again within the call only
after an attempt that failed before the wire; one handed to the wire is answered, transient, for its caller to decide.
`Billed` goes on any kind, `ByKey` included. No rule.

**Why:** The trial's vendor charged per lookup, and the two agents diverged: one keyed the lookup (`Acts.ByKey`, which a
vendor may not honour, and which made a lookup an External write), the other kept `Acts.Reads` and told operators to set
`Retries` to 0 (a deployment's setting, for every action of the provider, undone by the next operator who raises it). A
billed read isn't harmless to repeat, but only Levee's own retries repeat it unseen: a client's, a job's or a process's
retry is a run of the handler, which records the lookup as every run does. A connection's failure isn't taken as proof
nothing left: .NET's own handler resends on a new connection after a pooled one closed under it, and that one's failure
is what surfaces. No rule, because nothing in the code says a vendor bills, so leaving `Billed` off compiles whatever
Levee holds, and the docs carry it. Not a fourth kind, which would hold an action to one send across every runner: a
billed send's repeat costs, it doesn't act twice. What a send costs is apart from what it does: a vendor may hold a
charge to its key and still bill each request.
