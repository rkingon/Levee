# Changelog

## 0.18.3 (2026-12-18)

A fix release on 0.18.2, with no schema change: a browser whose person signed out starts its next guest with one action. A post fragment's failure no longer drops the cookie carrying the credential reserved for the browser's guest, so a funnel whose first answer is a fragment no longer answers `guest.unavailable` to every try after a sign-out, and the guest start that reserves the credential answers a `307` to the same address, `levee_reserved=1` in its query, which the browser follows with the same form, making the guest in it. A proxy in front of the web keeps that query parameter ([From 0.18.2 to 0.18.3](docs/deploying.md#from-0182-to-0183)).

**Upgrading:**

- **A guest start that reserves its guest's credential answers `307`, not `503`:** where the browser held a session that
  isn't live (after a sign-out, say), `SignInAsGuestAsync`'s `guest.unavailable` answered through `LeveeResults.Failure` or
  a fragment's failure is now a `307` to the same address, `levee_reserved=1` added to its query, which the browser follows
  with the same method and body, and that try makes the guest. An app or test that matched the first answer's `503` sees the
  `307` (an `HttpClient` follows it, re-sending a buffered body); a `fetch` with a streamed body can't follow a 307, so send
  a form's `FormData`. The post runs twice: an endpoint does nothing before the start it wouldn't do again. A try already
  sent again (`levee_reserved` in its query) that still presents no reservation, or one sent before a sign-out that retired
  its reservation, is answered `503` as before; one sent again after someone signed in meanwhile is refused
  `antiforgery.invalid`.
- **A fragment's failure keeps the response's cookies:** a post fragment or page fragment whose render fails (`OrFail`, a
  load's failure) used to clear every header before answering; the cookies already set on its response are now kept, as an
  endpoint's failure keeps them (but an antiforgery cookie minted for the form it was rendering), and the answer isn't stored.

### Levee.Web
- **One action starts a guest after a sign-out:** a funnel whose first answer is a post fragment answered every first answer
  after its person signed out `guest.unavailable`, since the fragment's failure cleared the cookie carrying the credential
  reserved for the guest; it's kept now, and the browser sends the form again itself with it
  ([A guest start the browser sends again](docs/decisions/a-guest-start-the-browser-sends-again.md),
  [Signing in](docs/web.md#in-production)).

## 0.18.2 (2026-12-18)

A fix release on 0.18.1, with no schema change: a third-party client's consent form that another tab's sign-in outdated goes back to its page with a fresh token, nothing granted, instead of refusing the client, as Device and Password already did. Deploying's upgrade sections read newest first, held by a test, and a flaky example test is fixed at its cause: an organization's invitation mail is answered before the next test reads the shared wire ([From 0.18.1 to 0.18.2](docs/deploying.md#from-0181-to-0182)).

### Levee.Identity.Host
- **A consent form another tab's sign-in outdated is its page again:** a third-party client's consent answered after the
  same account signed in again elsewhere goes back to the consent page with `?expired=1` and a fresh token, nothing
  granted, as Device and Password do, in place of `access_denied` "That consent isn't one waiting for your answer." for
  a consent that still was. Another account's answer is still refused to the client, and staff whose sign-in changed
  still sign in again for the connection ([Sign-in](docs/sign-in.md#the-pages)).

### Docs
- **[Deploying](docs/deploying.md#upgrading):** each release's upgrade section is in order, the newest first; "From 0.18.0
  to 0.18.1" sat after "From 0.14 to 0.15".

### Repository
- **Examples.Tests:** an organization's invitation a test sends answers its email and waits for it, as a tenant's does. Left to
  its job, the send went unanswered and its retries took the answer the next test on the shared wire had queued
  (`DigestMailTests` and `DigestResumeTests` failing at random).
