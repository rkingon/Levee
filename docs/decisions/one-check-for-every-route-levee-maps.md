---
status: built
release: 0.17.0
from: the maintainer
---

# One check for every route Levee maps: at Levee's literal paths

Built: the routes 0.17's modules map are held to the one startup check every route Levee maps is, the narrow one
([an app's routes are its own](an-apps-routes-are-its-own.md)). Once the Host has started, every endpoint mapped under its
groups, it refuses an endpoint of the app's own whose route is a plain literal path equal, ignoring case, to one of
Levee's (an operation's `POST {name}` made literal by each operation's name, a probe's, a web's, the provider's, a
resource's metadata at its path), on a method both take or on every method; or one at a path Levee answers before routing
(OpenIddict's endpoints, OpenID Connect's callbacks), or beneath a prefix it answers whole (the assets', a tenant's schemes'
callbacks). The app's endpoints compared are those of the routing table the Levee call mapped on, or of the group it
mapped in, read as the Host built them, at their path beneath its prefix. The refusal names the setting that moves Levee's,
or says to move the app's where the path is a specification's.

What's the app's to get right, left to routing and never compared:

- **A route with a parameter, a constraint, a catch-all or a segment of several parts**: the app's, and Levee's but where
  each value it answers makes it a literal path (an operation's name, a protected resource's path); anything in a group
  whose prefix has one; **an endpoint held to a host**, or in a group that holds its endpoints to one.
- **A webhook's route** (`MapLeveeWebhook`): it always names `{connection}`, a parameter its mapping refuses to be
  without, so it's never a literal path. One mapped where the operations' `POST {name}` takes the same requests
  (`/ops/{connection}` beside `MapLeveeOperations()` at `/ops`) is answered ambiguous at its first delivery; map it apart,
  as `/webhooks/<vendor>/{connection}`.
- **A route at a path the app passes Levee** (a consent's callback, `MapLeveeConsent("/callback", ...)`; a public API's
  prefix, `MapLeveeApi`) and Levee's development endpoints (the operations' hello, the dev provider's picker): none is a path
  of Levee's, so each is held to Levee's paths as the app's own endpoints are, and never compared with the app's.
- **Two of Levee's routes as mapped.** Levee's paths are still held apart as they're composed (`o.Paths` meeting another
  `o.Paths`, the identity's paths meeting the operations'), with the Fix on the one the app moved; two Levee calls mapped
  at one route (the probes mapped twice) are routing's.
- **Another branch's own `UseEndpoints`**, a routing table no request of this one meets.

**Why:** the check is there to catch the mistake an app makes, an endpoint of its own at a path Levee answers, and to name
the setting that moves it. Judging anything more means guessing what routing would choose (constraints sampled, hosts and
orders ranked, a group's routing table read from ASP.NET's internals), and a guess that's wrong refuses a Host that works
or names a clash that isn't. A literal path compared with a literal path is never wrong.

**Not taken:**

- **Routing emulated for every route Levee maps** (built first in 0.17, then withdrawn): a webhook's `{connection}` asked as
  a Guid where its connections are a root's rows, Levee's routes compared with each other across the Host's every table
  (a group's table found through the key ASP.NET keeps its route builder under), hosts and orders ranked per request host,
  constraints compared by sampling values. Each rule was another model of routing, refusing what routing might not; the
  internal key could change in any ASP.NET release.
- **A webhook's own tie check against the operations' `POST {name}`:** two parameterised routes, which the narrow check
  leaves to routing like every other.
- **The Host's every endpoint for the app's:** a branch's own `UseEndpoints` is a table no request of the app's meets.
