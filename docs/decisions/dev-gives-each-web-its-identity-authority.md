---
status: built
release: next
from: a consumer
---

# A web's `Identity:Authority` under `dotnet levee dev`

Built: where the one Host `dotnet levee dev` runs references Levee.Identity, each web is given that Host's URL as its
`Identity:Authority` (the variable `Identity__Authority`), beside `Levee:Platform`: `http://localhost:<port>`, as dev
serves it. A Host that signs no one in with Levee.Identity gives none, and the web's own settings stand.

**Why:** a web signing in against the Host had no authority in development but one typed into its settings, a port the
scaffold's launch profile leaves to dev (`http://127.0.0.1:0`) and dev moves when it's taken; and a web pointed at
`127.0.0.1` is refused the provider's tokens, whose issuer is the host name it's reached at, `localhost` as dev lists it.
Dev already knows both the Host's URL and that it runs the provider, so the web's authority is the Host's, as its
platform is.
