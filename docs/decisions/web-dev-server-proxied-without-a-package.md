---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# Vite proxied in development without a proxy package

Built: in Development the host forwards Vite's base (`/_vite/`), modules and HMR websocket alike, with plain
`HttpClient` and `ClientWebSocket` forwarding of its own, rather than YARP as the apps it was extracted from did.

**Why:** a Web's references are held to the shared framework, Levee and the app's own; a proxy package would be a
dependency every web carries into production for a development convenience.
