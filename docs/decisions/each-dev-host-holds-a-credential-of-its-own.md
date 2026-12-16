---
status: built
release: 0.17.1
from: an audit
---

# Each Host dev runs holds a credential of its own, not the run's token

Built: `dotnet levee dev` hands each Host it runs in Development a credential of that Host's own in `LEVEE_DEV_TOKEN`,
made from the run's token for its launch and project, and never the run's token itself ([the collector](../dev.md#the-collector)).
The collector takes it only on what a Host sends: its records, and a sign-in's take from a Host that signs people in.
Every other route takes the run's token, as the CLI and a browser's session hold it. Each proof the collector asks a
Host for before a replay or a playground call (`LEVEE-DEV-HELLO`, `LEVEE-DEV-OPERATIONS`, a replay's mark) is made with
that Host's credential. So a listener holding another Host's credential is refused as not the Host it's asked of, and a
Host's name or authority in the request proves nothing. A Host restarted by its watch keeps its credential, and a
launch that leaves the run, or whose dev ended, takes its Hosts' with it. A second `dotnet levee dev` of the checkout
makes its Hosts' credentials from the run's token it reads, and joins only a collector of the same tool. The Host's side
is unchanged: it reads `LEVEE_DEV_TOKEN` as it always did, so a Host on an earlier Levee runs under it.

**Why:** with one token for every Host, any Host of the run, its code or a dependency's, held what the CLI holds. It could
read every Host's calls and SQL, arm a sign-in, drive the playground as anyone, or replay a webhook into another Host,
and it could answer as another Host on a port that Host had held.

**Not taken:** credentials minted and kept by the collector, which a joined dev would have to be sent and a restart would
lose. Isolating the collector from code running as the developer: the run's token sits in a file of the checkout only
its user reads, and a Host's code runs as that user.
