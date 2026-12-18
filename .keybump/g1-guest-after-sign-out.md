---
bump: patch
---

## Levee.Web
- **A guest starts on the first form after a sign-out:** the answer that ends a browser's session (its sign-out, or an end
  the web makes as a request uses it) hands it the credential its next guest goes into, so the first form after makes the
  guest at once rather than answering `guest.unavailable` and making it on the form's next try. It's handed only by an
  answer to a request from the web's own pages (carrying the browser's antiforgery cookie) ending the browser's last
  session; otherwise, or where that answer was lost, the first form reserves one itself, as before. A reservation its
  session moved on from since is reserved afresh before a guest is asked of the provider for it
  ([Signing in](docs/web.md#in-production)).
