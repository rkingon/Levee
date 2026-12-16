---
status: built
release: 0.16.0
from: the maintainer
---

# Every route 0.16's dev features map at the app's path

Built: what 0.16's dev features map on a Host follows [every route at the app's path, under its
mount](every-route-at-the-apps-path-under-its-mount.md); nothing answers at `/_levee/...`.

- **Levee's dev provider's page** is `AddLeveeIdentity`'s `o.Paths.DevSignIn`, `/dev/sign-in` unless moved: its pages
  (`{DevSignIn}/{handle}`, `{DevSignIn}/refused`), the redirect a stood-in challenge is sent on and its binding cookie are
  beneath it, under the Host's mount. It's refused as the Host composes where it isn't a path of the Host's own or has a
  `;`; where the picker is mapped (under `dotnet levee dev`, in Development), where a route of the provider's answers one
  segment beneath it, as the picker does, and as the Host starts, where an endpoint of the app's own is mapped at
  `{DevSignIn}/refused`.
- **The collector's proofs take no path.** Before a webhook's replay or a playground's call, the collector asks the Host
  to prove it holds the run's token by a method of its own, `LEVEE-DEV-HELLO`: a webhook's at the Host's root, naming no
  route or connection until the Host proved itself, and the operations' at their own path, an anonymous endpoint of their
  group, its proof bound to that path.
- **The playground calls the operations where the Host put them:** `/ops`, or the path named beside the Host (its
  `o.Paths.Operations` under any group it maps them in), kept by the page.
- **`dotnet levee dev signin`** and the page's sign-in open a web's `/sign-in` unless `--path` names where its
  `o.Paths.SignIn` moved it.

The collector's own routes are on its own listener and origin, not the app's, so they stay the tool's.

Not taken:

- **`/_levee/dev/...` kept as a development-only exception:** the picker is a page at the app's origin, and the proofs
  need no path at all.
- **The Host announcing its operations' path to the collector:** dev hands a Host the collector's address and the run's
  token, not which of its runnables it is, so an announcement needs a new handoff for one input the page keeps once named.

Not yet:

- **The picker's page is Levee's own text**, not the app's component, as Levee.Identity's other pages are the provider's
  defaults until [they're the app's components](an-identity-page-the-apps-own-component.md); it's mapped under
  `dotnet levee dev`, in Development, alone.

**Why:** an app owns every URL its people see, and the Host it deploys; a dev feature maps on the app's Host too, so its
path is held to the same rule, and a handshake between two of Levee's own processes needs no path of the app's. The same
shapes as 0.17.0's, so the two releases meet without a second answer.
