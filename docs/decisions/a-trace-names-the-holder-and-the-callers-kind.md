---
status: built
release: 0.17.0
from: a trial
---

# A dev trace names the holder a call ran as, and a client as a client

Built: a trace's `principal` carries `holder` (the app's opaque key, `agent:42`: the holder inside the scope the call was
held to, or, for one refused before it ran in a scope, the one its caller holds; absent for a call of the whole scope), and
its `kind` says `client` for a server's client or a key (`[SignedIn(Caller.Client)]`, `Caller.ParentClient`, or a scoped
principal that's no member) and `delegate` for a third-party client acting for a member, beside `member`, `guest`,
`staff`, `platform` and `anonymous`. `[SignedIn]` decides where the principal declares it, over the kind it records (the
platform's back office, recorded as an operator, is `platform`); a job's stored principal, before it's restored, is a
member, guest or client as whoever enqueued it was. `dotnet levee dev trace` writes it as
`client agent-1 in acme holding agent:42`, as does the UI; `--json` serves the records as kept.

**Why:** in a release about holders, a held write's trace (and its job's) said `principal {subject, kind, scope}` and an
API key's caller `member`: which agent did it couldn't be read from the trace. The holder is the app's key, never a
secret, and the scope's own, as the audit already keeps it.

**Not taken:** a new constructor member of the record (a Host's record without it would be refused by a collector that
requires it); the collector and the Host are one release, as every package and the tool are, so a newer Host's `client`
read by an older collector is dropped as any record of a shape it doesn't know.
