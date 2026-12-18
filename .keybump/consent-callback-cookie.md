---
bump: patch
---

## Levee.AspNetCore
- **A consent's callback keeps the browser's antiforgery cookie:** the vendor's return, finished, declined or refused, replaces
  no antiforgery cookie the browser holds, though the app's middleware minted a token for that request, so a form open in
  another tab still posts.

## Docs
- **The connections guide says what a Host consent's token is bound to:** under `Levee.Identity.Session` (or an alias of
  the app's forwarding to it), the person and that one sign-in of theirs; under a scheme of the app's own, the person. And
  its stated limit: the app's own page the vendor's return lands on is the app's, where middleware minting a token on
  every request may replace the browser's cookie as any link from another site would.
