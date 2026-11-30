---
status: built
release: 0.0.1-alpha.6
from: a trial
---

# The scaffold's Host listened on port 5000, which macOS's AirPlay holds

Built: no port is fixed. `dotnet levee dev` gives each Host and web its port: `--port Name=NNNN`, else its
`launchSettings.json`'s `applicationUrl`, else the one it had last time (the app's `.levee/dev-ports.json`) while it's
free, else a free one from 5100 up, and gives each web the Host's URL as its `Levee:Platform`, listing where each listens once
they all do. A port named on purpose that's taken refuses the run, naming what holds it; a remembered one moves, saying
so. The scaffold's `applicationUrl` is `http://127.0.0.1:0`, so a project run alone takes a free port, and a web has no
`Levee:Platform` of its own, so one run alone without it refuses to start with its `Fix:`.

**Why:** a fixed port collides with whatever else the machine runs (AirPlay listens on every address at 5000, so a bind
to 127.0.0.1 alone succeeds and localhost still reaches it), and a web whose `Levee:Platform` names a fixed port follows it
wherever it's wrong. Remembering keeps a URL stable from one run to the next, which is what a fixed port was for.
