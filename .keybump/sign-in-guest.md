---
bump: patch
---

## Upgrading
- **A web's guest is merged only once the app's decision (`Decides`) admits the person to that web:** the provider asks it
  at the authorization and at the code exchange, before any merge, so a decision that admits only members refuses a
  first-time person who carries a guest, the guest and its work kept. Admit a first-time person where the guest's work
  should become theirs.
- **A guest is merged into an account of its own, never promoted in place:** a person signing up while their web holds a
  guest gets the account that sign-up makes, and `Guests(...)`'s operation is sent with a `Member` that isn't the guest's
  `Partition`, where the guest's subject became the person's; a handler that moves the work to the member already takes both.
- **A code 0.14 sent, or a password registration it began, starts over:** a code's flow 0.14 sealed opens as none (a code it
  sent, a password registration it began on a guest) and a credential it attached to a guest signs no one in; a guest's
  merge it decided and didn't finish refuses the upgrade until 0.14 finishes it. What it finished stays: a guest it promoted
  in place is the person's ([a 0.14 session signs in again](docs/decisions/a-0-14-session-signs-in-again.md)). Every 0.14
  process is stopped before the upgrade ([Deploying](docs/deploying.md#from-014-to-015)).
- **A web's session whose access token expired while the provider couldn't refresh it is kept,** where it was ended and its
  cookie cleared: the provider out of reach, failing, or asking to be asked again (a guest's move under way), the request
  is refused 503 `session.unavailable` (a page of the web's own, htmx the problem, a live page's recheck an empty 503) and
  the next request asks again, until the session's own end; the web's sign-in path still starts a sign-in. An app that
  read a 401 there as "sign in again" reads 503 as "try again".
- **An identity login held under 4 connections is refused at start with guests declared,** as it was with third-party
  clients: sign-in's sweep holds a connection for its run while it takes another, as a consent holds one for its turn while
  it takes another. Raise `Postgres:Logins:<identity>:MaxConnections` to 4 or more where a ceiling is set.
- **An ended session's provider cookie is rejected without being deleted:** a request sent before a later sign-in wrote
  over it can't clear that sign-in.
- **A web's refresh answered only after the token it brings has expired keeps the session** (503 `session.unavailable`,
  the answer's refresh token kept for the next request), where it ended it. The web's sign-in path answers the same there.
- **A web's merge whose guest's session ended first answers `guest_ended`** (the web's refused page), and a web's sign-out
  over a store of the app's own ends its guest's session at the provider (`connect/guest/end`, any confidential web) before
  clearing its cookie: an unreachable provider leaves the browser as it is.
- **A web's sign-in over the provider's guest it holds merges that guest,** as it does a guest it made: the challenge asks
  a fresh login (`prompt=login`), where a person the provider already had signed in went on without asking, and the
  callback asks `connect/guest/merge` with the guest's token. `connect/guest/merge` takes any confidential web for a
  provider's guest it proves by its token; a guest a web started still needs the web registered for guests. A sign-in
  begun with no one that comes back to a guest held since (another tab's), a guest's start included, writes nothing and
  offers a try that merges it. **Upgrade every Identity replica before the webs:** an earlier Identity answers a provider's
  guest's merge `guest_gone`, and the web signs the person in without it, as it did before.
- **A web's refresh refused for its own credentials (`invalid_client`, a secret rolled on one replica first) keeps the
  session,** as a provider out of reach does (503 `session.unavailable` past the access token's expiry), logged at Error,
  where it ended the session and cleared its cookie, a guest's only credential; it goes on once the credentials hold.

## Levee.Identity
- **A guest kept when its sign-in is refused:** its work moves at the very end of its web's sign-in, once the provider and
  the app's decision have admitted the person ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)); a
  refused or failed sign-in leaves the guest's session, tokens and work as they were, nothing attached to it and nothing
  decided.
- **A web's merge takes the provider's guest the web holds** (`connect/guest/merge`, proved by the guest's token issued to
  that web, any confidential web).
- **A guest's promotion runs in the guest's partition as its operation is read back from its wire,** refused before its
  handler where that names another.
- **A passkey's sign-in Identity didn't keep (its count and state) signs no one in.**
- **A return address held to what the browser reads as this site's:** a control character (a tab, a newline), `/\` or
  `~/` goes home, `/`, where the external login's confirmation answered 500
  ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).
- **A guest's session ends at once:** a sign-out, a revocation or a web's sign-out through `connect/guest/end` ends it, and
  a move begins only over a session not ended. The password page refuses a guest.

## Levee
- **`LeveeErrors.SessionUnavailable` (`session.unavailable`, 503):** a web's request refused while its session's expired
  token couldn't be refreshed, the session kept.

## Levee.Web
- **A web never signs out a guest the provider hasn't ended:** over a store of the app's own, `SignOut` ends the guest's
  session at the provider first and writes nothing where it can't be asked; a front-channel sign-out leaves a guest's
  cookie as it is. A refresh answered late keeps its new refresh token, written as the cookie's handler writes a sign-in
  (its ticket store too), and refuses that request (`session.unavailable`).
- **A web's session outlives a refresh the provider can't answer:** past its access token's expiry the request is refused
  (`session.unavailable`) and the cookie kept, never cleared, so a guest, whose cookie is its only credential, goes on
  once its move is settled, and a person once the provider is back; the web's sign-in path (its GET) goes on as no
  one, so a sign-in carrying a guest's merge still to be answered starts from it, and the refusing page offers it; one
  that comes back to another guest's session kept so writes nothing over it.
- **A sign-in over the provider's guest the web holds merges it,** its challenge bound to the guest as a web-made guest's
  is; an unbound sign-in coming back to a guest held since writes nothing. A refresh refused `invalid_client` keeps the
  session as a provider out of reach does.
- **A web's guest whose merge the app refuses is kept:** the provider answers `guest_refused`, and the web writes no
  cookie and answers its refused sign-in's page (400), the guest's session as it was.
- **Development's sign-in (`MapLeveeDevelopmentSignIn`) holds its return address as every sign-in does:** one with a control
  character goes home.
