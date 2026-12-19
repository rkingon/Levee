---
bump: patch
---

## Levee.Web
- **The first-party helpers answer what they can't hold, never throw it:** a code's send or check the provider answers
  200 with a lifetime, time or hourly count missing or out of the clock's range, or with nothing the web can read, is
  `sign_in.unavailable`; so is a send whose flow the web's Data Protection key ring can't seal, which leaves the browser's
  other flows as they were.
- **A first-party sign-in whose request stops before its session is written revokes the tokens it was issued**, under its
  own bound; where the session may hold them after all (its record possibly kept, its cookie never sent), they're left to
  it. A helper passed no token of its own whose request stops answers `sign_in.unavailable`, as before.

## Docs
- **deploying.md, From 0.18.2 to 0.19.0:** a web started beside a 0.18.2 Host signs people in within about 30 seconds of
  the Host's roll, while requests keep coming, where it said a moment later.

## Repository
- **The first-party funnel test asserts the browser became the person** the phone proved, in the sign-in's own request
  and the next, never the guest it was.
