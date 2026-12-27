---
status: built
release: 0.26.0
from: a consumer
---

# A Host's https under `dotnet levee dev --port`, its issuer following it

Built: `--port Name=https:NNNN` gives a project its https port (beside `--port Name=NNNN`'s http, one of each at most, in
place of its launch profile's URLs), so a second checkout's dev runs beside the first's with no tracked file changed. Where a
Host that signs in pins its `Identity:Issuer` on this machine (`https://localhost:5443/`), dev sets its issuer this run to
that URL on the port it serves the issuer's scheme at (`Identity__Issuer`), saying so, and says what to pass where it serves
it no such scheme; each web's `Identity:Authority` is then that issuer ([Dev](../dev.md#two-checkouts-side-by-side)).

**Why:** a Host whose issuer must be https (one that takes third-party clients) pins it in its launch profile. With another
checkout's Host on that port, `--port` gave it http alone, and an http issuer refuses the start; overriding Kestrel by
variables reached every process, so the webs failed to bind. The only way out was editing the launch profile by hand.

Not taken:
- **Moving a pinned https port when it's taken:** a port named on purpose never moves; the refusal names
  `--port Name=https:NNNN`.
- **An issuer set in code** (`o.Issuer`): it wins over the setting, so dev can't move it, and the Host is served as that
  issuer whatever port dev gives it.
