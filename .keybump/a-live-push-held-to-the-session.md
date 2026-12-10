---
bump: patch
---

## Levee.Web
- **A live page's push is rendered with the session's token as it is now:** a stream that pushes ends at the sign-in's
  `Recheck` after the session's last refresh, as well as near its token's expiry, and the browser opens it again with a
  request that refreshes the session (or signs in again). It held its opening token until near that token's expiry,
  past the `Recheck` that bounds how long any other request goes on after the provider ended the session.
  A burst whose render crosses that deadline sends none of it, a render refused past it included, and a push rendered in
  time but whose turn to be written comes past it, behind a browser slow to read, isn't sent. A stream whose callback
  makes its pushes (`Live(subscription, each)`) is held to the deadline from its first push as a stream of named pushes
  is, so it ends when due though it's idle, rather than at its next push.
  `LeveeWebOptions.LiveRecheck` asks only who the browser is signed in as: its answer never extends the push deadline.
  A refresh's answer that left the refresh token as it was, naming none or the same one back, is shared no longer than
  `Recheck`, so a stream opened a recheck after it is refreshed anew rather than ended at once.

## Docs
- **[Web](docs/web.md#live-pages):** which recheck governs what a live page's stream sends.
