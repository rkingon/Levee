---
status: built
release: 0.17.0
from: the maintainer
---

# Every route 0.17 added or moved at the app's path, its dev features' too

Built: the routes 0.17's modules, consent and dev features map follow [every route at the app's path, under its
mount](every-route-at-the-apps-path-under-its-mount.md); nothing answers at `/_levee/...`.

- **Levee's dev provider's page** is `AddLeveeIdentity`'s `o.Paths.DevSignIn`, `/dev/sign-in` unless moved: its pages
  (`{DevSignIn}/{handle}`, `{DevSignIn}/refused`), the redirect a stood-in challenge is sent on and its binding cookie are
  beneath it, under the Host's mount. It's refused as the Host composes where it isn't a path of the Host's own or has a
  `;`, and, where the picker is mapped (under `dotnet levee dev`, in Development), where a route of the provider's answers
  one segment beneath it, as the picker does.
- **The collector's proofs take no path.** Before a webhook's replay or a playground's call, the collector asks the Host
  to prove it holds the run's token by a method of its own, `LEVEE-DEV-HELLO`: a webhook's at the Host's root, naming no
  route or connection until the Host proved itself, and the operations' at their own path, an anonymous endpoint of their
  group (a grouped mapping and the group's authorization keep it), its proof bound to that path.
- **The playground calls the operations where the Host says they are:** asked at the Host's root by a method of its own,
  `LEVEE-DEV-OPERATIONS`, a Host that maps them on the app names their paths, its answer proved with the run's token over
  the paths it names; then the operations' hello at the path chosen, and the call on that connection. A Host mapping them
  in a group of its own names none, and the page's path beside the Host (its `o.Paths.Operations` under the group) stands.
- **`dotnet levee dev signin`** opens a web's `/sign-in` unless `--path` names where its `o.Paths.SignIn` moved it, as
  the page's sign-in does.
- **A consent's return address is held to the app's mount**, in a web and a Host part alike: under `/app`, a `returnUrl`
  outside it (or one whose dot segment leaves it) goes to `/app/`, as a web's sign-in does. A callback mapped as a template
  (`/vendors/{vendor}/callback`) still finishes the attempt whose redirect URI the request reached.

The rest of what 0.17 moved already follows the rule: Levee.Identity.Host's endpoints, pages and a tenant's schemes'
callbacks are `o.Paths`, the discovery documents and a resource's metadata where their specifications put them; a
webhook's route (`MapLeveeWebhook`), a public API's prefix (`MapLeveeApi`) and a consent's callback (`MapLeveeConsent`) are
the app's own argument, routed beneath its mount; Levee.ApiAccess.Host, Levee.Events, Levee.Webhooks and
Levee.Invitations map no route. The collector's own routes are on its own listener, not the app's.

Not taken:

- **`/_levee/dev/...` kept as a development-only exception:** the picker is a page at the app's origin, and the proofs
  need no path at all, so nothing justified one.
- **The Host announcing its operations' path to the collector as it starts:** dev hands a Host the collector's address and
  the run's token, not which of its runnables it is, so an announcement needs a new handoff, an ingest route and launch
  state; the collector asks the Host it's about to call instead, at its root, the same proof the hellos take.
- **The webhook's hello at the replay's route:** a listener that isn't the Host would learn the route and its connection
  before proving anything.
- **The picker's path checked against the Host's operations and probes:** those are judged as configured, not as mapped
  (a group, or no `MapLeveeOperations`), and the picker is mapped only under dev; a path the operations already answer is
  answered ambiguous at its first request.

Built since: every route 0.17 maps is held to the startup check every route Levee maps is, an app's endpoint refused only
at Levee's very literal path; a webhook's route, which names `{connection}`, is left to routing
([one check for every route Levee maps](one-check-for-every-route-levee-maps.md)).

Built since, too: a consent's refusal is the app's page, at its status
([a consent's refusal is the app's page](a-consents-refusal-is-the-apps-page.md)).

Not taken, again:

- **The dev picker's page as the app's component:** it's development's alone, mapped only under `dotnet levee dev`, a page
  no person of the app's sees in production; it stays Levee's own.

**Why:** an app owns every URL its people see, and the Host it deploys; Levee's paths are plain defaults it moves where it
composes that part. A dev feature maps on the app's Host too, so its path is held to the same rule, and a handshake
between two of Levee's own processes needs no path of the app's.

Built since: the form's page, the begin and the callback are mapped by one call, the begin marked and its token checked for the
session by Levee, and the callback a literal path the begin holds the redirect URI to; `LeveeConsent.Begin` is gone
([a consent mapped by one call](a-consent-mapped-by-one-call.md)).
