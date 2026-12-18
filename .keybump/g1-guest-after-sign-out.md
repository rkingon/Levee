---
bump: patch
---

## Levee.Web
- **A guest starts on the first form after a sign-out:** the answer that ends a browser's session (its sign-out, from this
  site or another, or an end the web makes as a request uses it) hands it the credential its next guest goes into, so the
  first form after makes the guest at once rather than answering `guest.unavailable` and making it on the form's next try.
  A browser that never got that answer is answered `guest.unavailable` with a reservation of its own, as before (after half
  a minute, where the end came from another site); a reservation its session moved on from since is reserved afresh before
  a guest is asked of the provider for it
  ([Signing in](docs/web.md#in-production)).
