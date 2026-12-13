---
status: open
release: next
from: the maintainer
---

# Signing in locally needs Google, its secrets in a `.env` and a fixed port

Open, slotted into [0.16.0](../roadmap.md#0160): under `dotnet levee dev`, a Host that signs people in stands Levee's own dev provider in for every external scheme, those added at start and those the app supplies, unless `Identity:Dev:Real` names it. "Sign in with Google" lands on a page of the Host's own, where you name who signs in, and comes back through Google's own handler and callback, so provisioning, vouched addresses, a tenant's routing, a guest's merge and the app's decisions all run. `dotnet levee dev signin <web> --as <email>` arms the next sign-in, so it skips the page. It's [what local development does for what the app doesn't own](local-development-stands-in-for-what-the-app-doesnt-own.md), for identity providers ([sign in](../dev.md#sign-in)).

**Why:** a web that signs in only with Google can't be signed into locally without Google's client registration, its secret and the port its redirect URI names, and a tenant's own provider can't be reached from a laptop at all; Levee shouldn't lean on any one provider for a developer to sign in. Standing in for the provider, below its handler, keeps the external-login path the app runs in production the one it runs locally.
