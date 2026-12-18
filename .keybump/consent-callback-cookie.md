---
bump: patch
---

## Levee.AspNetCore
- **A consent's callback keeps the browser's antiforgery cookie:** the vendor's return, finished, declined or refused, replaces
  no antiforgery cookie the browser holds, though the app's middleware minted a token for that request, so a form open in
  another tab still posts.

## Docs
- **The connections guide says what a Host consent's token is bound to:** under `Levee.Identity.Session`, the person and
  that one sign-in of theirs; under a scheme of the app's own, the person.
