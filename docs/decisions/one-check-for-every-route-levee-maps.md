---
status: built
release: next
from: the maintainer
---

# One check for every route Levee maps

Built: a webhook's route (`MapLeveeWebhook`) is a route Levee maps, held apart by the same check as the operations', the
probes', a web's and the provider's: once the Host has started, every endpoint mapped under its groups, a start is refused
where routing would choose another endpoint over one of Levee's, or tie with it, for a request Levee's is there to answer.
The other may be the app's own endpoint or another of Levee's (the operations' `POST {name}` beside a webhook, two
webhooks, the probes mapped twice), and the refusal names both moves: Levee's setting, or the webhook's route, and the
other's. The narrower check a webhook had of its own (a tie with `POST {name}` alone, segment by segment) is gone.

- **What a route is asked:** an operation's `POST {name}` with each operation's name; a webhook's `{connection}` with a
  Guid written as its key is, where its source's connections are a root's rows (`ConnectFrom`), or any value where the
  app's own lookup (`o.Connect`) takes it. So `POST /hooks/status` beside `/hooks/{connection}` starts for a root's
  webhook, and is refused for one the app connects.
- **As routing chooses:** a request's host is routed to the endpoints its most specific host names (a port read as a
  number) before order, precedence or methods rank them, unless the table holds a dynamic endpoint (a fallback to a page),
  where hosts only drop what they don't match; a trailing optional parameter may be left out; two segments written alike
  take the same values, and a segment of several parts beside a parameter may; otherwise values are sampled, as routing's
  own constraints take them.
- **Where:** the app's endpoints are held apart in the routing table the Levee call mapped on, as before. Levee's against
  each other are read from the Host's every endpoint, since a group names no builder it's in: the operations in
  `MapGroup("/{tenant:guid}")` and a webhook in `MapGroup("/{tenant:guid}/ops")` meet only there. Two known to be in two
  routing tables (two branches' own `UseEndpoints`, mapped there or in a group of theirs) are never held against each other.
- **A path answered before routing** (OpenID Connect's callbacks, Vite's prefix, the provider's endpoints) refuses an
  app's endpoint whose route is that literal path, as before, and one of Levee's wherever a value it answers is that path.
- **The inbound module runs the checks** where its Host composes no unit of work's package that would.

Covered: the routes that carry Levee's route metadata. A consent's callback (`MapLeveeConsent`), the operations'
development hello and the provider's development picker are held apart from those as the app's own endpoints are, not
from each other.

**Why:** two checks answered one question (does routing send a request Levee answers elsewhere?) with two models of
routing, so a webhook beside the operations was judged by one and beside the app's endpoint by none. One predicate holds
every route Levee maps alike, and whichever of two Levee routes the app moves, the refusal says how.

**Not taken:**

- **The webhook's tie-only rule kept beside it:** a webhook that the operations' route outranks loses every delivery, and
  one that outranks it every operation; refusing only an exact tie missed both.
- **The Host's every endpoint for the app's too:** a branch's own `UseEndpoints` is a table no request of the app's
  meets, and refusing the app's endpoint there refuses a Host that works.
- **Only the table each call mapped on:** two Levee mappings in two groups would never be compared. The cost of reading
  the whole Host: a group of the app's own, mapped before routing is used, names no table, so its route is compared with a
  branch's; the same route in both is refused though no request meets both.
- **`{connection}` asked as any value for every source:** a root's connection is a Guid as written, and every literal of
  the app's beside the webhook would have been refused.
- **A constraint solver:** routing's constraints are checked by sampling; two segments written alike always meet.
