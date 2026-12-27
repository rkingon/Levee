---
bump: minor
---

## Levee
- **`OperationContext.Access`: what the caller may do here,** for a page hiding the buttons its person can't use. A
  member's: the words their roles in the operation's scope grant together, held to what their credential was issued (a
  delegate's consent, a job's enqueuer's); any other caller's: its credential's words; null where nothing limits it. It's
  the same ceiling a grant, an invitation or a key is held to, and it only tells: every call is still the policy's. A read
  that reads it isn't kept, nor any read it's part of
  ([What a caller may do here](docs/security.md#what-a-caller-may-do-here), [the decision](docs/decisions/what-a-caller-may-do-here.md)).
- **A listing at a place hides what the caller's roles there don't grant:** a member's its credential binds to a partition (a
  delegate's), and a member's that names one (`GET /ops?scope=`, `?parent=`). A joining write, an
  operation of every scope's and one of the other level stay listed by the policy. A member its credential binds to a partition (a delegate) is listed
  by its member's roles there now, and one no longer a member there is answered `scope.member` rather than its consented
  tools; a person naming no place is listed as before ([What a caller is shown](docs/security.md#what-a-caller-is-shown)).

## Levee.AspNetCore
- **`GET /ops?scope=<scope key>` or `?parent=<parent>`** lists at that place, by the member's roles there; only a member
  names one (`scope.violation` otherwise), one at most (`input.invalid`). Every answer of `GET /ops`, a refusal too, is
  `Cache-Control: private`.

## Levee.Mcp
- **A delegate's `tools/list` hides what its member's roles in its partition don't grant,** as of the listing; a remote
  projection sees it through the Host's `GET /ops`.

## Levee.Analyzers
- **LEVEE041 refuses `context.Access` in a shared cached read's handler,** as it refuses `context.Principal` and
  `context.Roles`.
