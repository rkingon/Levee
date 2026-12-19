---
bump: patch
---

## Levee.Web
- **The first-party helpers answer what they can't hold, never throw it:** a provider's answer whose lifetime, time or
  hourly count is missing or out of the clock's range, or a 200 the web can't read, is `sign_in.unavailable`; so is a send
  whose flow the web's Data Protection key ring can't seal, which leaves the browser's other flows as they were.
- **A first-party sign-in whose request stops before its session is written revokes the tokens it was issued**, under its
  own bound; where the session may hold them after all (its record kept, its cookie never sent), they're left to it.

## Docs
- **deploying.md, From 0.18.2 to 0.19.0:** a web started beside a 0.18.2 Host signs people in within about 30 seconds of
  the Host's roll, while requests keep coming, where it said a moment later.

## Repository
- **The first-party funnel test asserts the browser became the person** the phone proved, in the sign-in's own request
  and the next, never the guest it was.
