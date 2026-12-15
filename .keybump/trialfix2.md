---
bump: patch
---

## Levee.Identity
- **A sign-in page's form whose token no longer holds is its page again, never a blank 400:** posted after another tab
  signed in or out (or with the browser's antiforgery cookie gone), it's answered 303 to the page it was on (Login,
  Register, a code's own flow, each under the Host's path base and wherever `o.Paths.Pages` moved it), its return kept and
  a fresh token, the layout saying "This page expired. Please try again."; sent again, it goes on. A passkey's options asked
  with one are answered 400 "This page expired. Reload it and try again.", which the page's script shows
  ([decision](docs/decisions/a-stale-sign-in-form-is-its-page-again.md)).
- **A passkey offered after registering goes on to the client:** the account made by a code from the registration page
  was offered no passkey (`add=1` never read as the page's flag), and the authorization it went on to wasn't bound to that
  sign-in, so a web carrying a guest asked the person to sign in again and its guest's work didn't move. The offer and its
  "Not now" now go on to that authorization, proved for that sign-in alone, and the offer itself is that sign-in's: once
  another account signs in on the browser, the page says it was for an earlier sign-in and goes on to sign in again,
  adding no passkey to either.

## Docs
- **What a request under an over session sees:** neither a session's end nor a sign-out deletes its credential cookie;
  past the moment a session ended on a request (thirty seconds), and from the next request after a sign-out in another tab,
  the browser is no one, and what needs someone asks for a sign-in ([Webs](docs/web.md#in-production)).
- **A 0.14 web moves its document into a layout component** (`Components/Shell.razor`, `App.razor` becoming
  `<Shell><Routes /></Shell>`) before its sign-in pages compile ([deploying](docs/deploying.md#from-014-to-015)).
