---
bump: patch
---

## Upgrading
- **A sign-in carrying a guest is asked the app's decision (`Decides`) for its client before the guest is merged:** a
  decision that admits only members now refuses a first-time person who carries a guest, the guest and its work kept,
  as a web's merge already did. Admit a first-time person where the guest's work should become theirs.
- **A guest is merged into an account of its own, never promoted in place:** a guest signing up, by a password, a
  passkey, a code or an external login, gets the account that sign-up makes and `Guests(...)`'s operation is sent with a
  `Member` that isn't the guest's `Partition`, where the guest's subject became the person's; a handler that moves the
  work to the member already takes both. A promotion an earlier release decided in place, finished by this one, still
  names the guest as both.
- **Through a rolling deploy:** a code's flow this release began isn't read by an earlier replica, so a code sent again
  there starts over, and a password registration sent again there is made of its address alone; an earlier replica
  finishing a promotion it decided in place can still end the sessions of the person it became, as it could before. An
  earlier replica finishing a guest's merge doesn't wait for this release's turn on it, so a merge this release undid,
  the app refusing it, can still be finished by an earlier replica's retry the app no longer refuses.
- **A guest's refresh while its merge is decided and not finished answers `temporarily_unavailable`,** where it answered
  `invalid_grant` and ended the guest's grant: a merge the app refuses leaves the guest's tokens as they were.
- **A web's session whose access token expired while the provider couldn't refresh it is kept,** where it was ended and its
  cookie cleared: the provider out of reach, failing, or asking to be asked again (a guest's merge undecided), the request
  is refused 503 `session.unavailable` (a page of the web's own, htmx the problem, a live page's recheck an empty 503) and
  the next request asks again, until the session's own end; the web's sign-in path still starts a sign-in. An app that
  read a 401 there as "sign in again" reads 503 as "try again".
- **An identity login held under 4 connections is refused at start with guests declared,** as it was with third-party
  clients: sign-in's sweep holds a connection for its run while it takes a guest's turn, as a consent holds one for its
  turn while it takes another. Raise `Postgres:Logins:<identity>:MaxConnections` to 4 or more where a ceiling is set.
- **A sign-in on a browser whose guest's merge is decided and not finished signs no one in,** the page asking to try
  again, where it signed the person in and lost the browser's guest; a web's merge another transfer holds answers
  `temporarily_unavailable` (the web's failure page) where it answered `guest_gone`. A merge decided longer ago than the
  dispatcher keeps its answer still lets the person go on without it.
- **A guest's password registration an earlier release began, finished by this one:** its code makes the person of the
  proved address alone, the password chosen on the earlier replica not carried over, and signs them in by that code;
  they set a password on `Identity/Account/Password` within ten minutes of it, or after signing in by a code again.
- **Schema: `identity.levee_ended_sessions` gains `replaced_by`** (the Identity store's migration `SessionReplacements`,
  applied as its other migrations are): the session that replaced a guest's on its browser.
- **A guest replaced on a browser ends that browser session of it for every client it reached:** another guest's link or
  native handoff at the provider, or a web's guest link over the web's own guest. A web that took a provider's guest through
  that browser session finds it ended at its next refresh, as the browser no longer holds that guest. An ended session's
  provider cookie is now rejected without being deleted.
- **A guest's sign-out, or its refresh token's revocation, while its merge is decided and unresolved is refused,** where it
  ended the session: the provider's sign-out page asks to try again, its end-session endpoint and revocation answer
  `temporarily_unavailable`, a web's `SignOut` of a guest answers 503 `session.unavailable` with the cookie kept, and so
  does one whose guest's session the provider can't be asked to end. A refused refresh or a grant the app no longer
  admits for a guest waits the same way.
- **A web's refresh answered only after the token it brings has expired keeps the session** (503 `session.unavailable`,
  the answer's refresh token kept for the next request), where it ended it. The web's sign-in path answers the same there.
- **A web's merge whose guest's session ended first answers `guest_ended`** (the web's refused page), and a web's sign-in
  callback asks the provider to end a guest's session (`connect/guest/end`, any confidential web) before writing another's
  cookie over it: a pending merge, an unreachable provider, or a session another tab signed out first leaves the browser as
  it is, the failure page offering to try again.
- **A replacement of a guest's session is leave to write that successor alone:** `connect/guest/end` answers a
  replacement `ended` only where it ended the session or the same successor did before, and `guest_ended` where another
  successor did (another tab's link), as it did where a sign-out had; an outright end (a sign-out, a revocation) is still
  answered `ended` however the session ended.
- **A web's sign-in over the provider's guest it holds merges that guest,** as it does a guest it made: the challenge asks
  a fresh login (`prompt=login`), where a person the provider already had signed in went on without asking, and the
  callback asks `connect/guest/merge` with the guest's token, so the guest's work moves even where the provider's own
  cookie for it lapsed, where it was ended and its work left behind. `connect/guest/merge` takes any confidential web for a
  provider's guest it proves by its token; a guest a web started still needs the web registered for guests. A sign-in
  begun with no one that comes back to a guest held since (another tab's, the web's or the provider's), a guest's start
  included, writes nothing and offers a try that merges it. **Upgrade every Identity replica before the webs:** an earlier
  Identity answers a provider's guest's merge `guest_gone`, and the web signs the person in without it, as it did before.
- **A guest's link opened past the web's recheck comes back as that guest,** where the web's refused refresh (the link
  ended the session it replaces) started an ordinary sign-in that asked the guest to log in.
- **A web's refresh refused for its own credentials (`invalid_client`, a secret rolled on one replica first) keeps the
  session,** as a provider out of reach does (503 `session.unavailable` past the access token's expiry), logged at Error,
  where it ended the session and cleared its cookie, a guest's only credential; it goes on once the credentials hold.
- **An earlier release's guest registration flow** (0.14's, its guest carried by the flow alone) is held by the guest's turn
  as a cookie's guest is, but not tied to a session: a resend to its address carries it on.

## Levee.Identity
- **A guest kept when its sign-in is refused:** its work moves last, once the account's provisioning has committed,
  Identity's checks pass and the app's decision admits the person to the client the sign-in goes back to; a refused or
  failed sign-in leaves the guest's cookie, tokens and work as they were, nothing attached to it and nothing decided.
  The client is read from its registration as it is now, `Decides` declared or not: one removed while the sign-in was
  under way, or a return address carried through more of the provider's pages than are followed, or naming two, is
  refused. A merge the app's `Guests(...)` operation refuses on its first send, with nothing committed, is undone in the
  same turn: the sign-in says so (`Unmerged`) and the guest is as it was, its work never sent again by the sweep. A
  refusal after a send that failed as one that may have committed leaves the merge decided for the sweep, as before
  ([decision](docs/decisions/a-guest-kept-when-its-sign-in-is-refused.md)). Until it's finished or undone, the guest's
  browser stays the guest's: a sign-in there (a retry, another tab) asks to try again, writing no cookie and making or
  spending nothing (no account, no code, no provider's answer, no passkey), a code asked for there is sent none and the
  one already sent still signs in, a native app's handoff or another guest's link waits, and a web's merge for another
  transfer is unfinished, not gone; so a refusal gives the guest back to whoever held it. A handoff or a link taken onto a
  browser holding a guest holds that guest's turn from its last check through the proof spent and the cookie written, as
  a code asked for does through the code made and its flow, so a merge decided after the page's first check is waited
  out, never raced: each does what it does in the turn on the turn's own connection.
- **A web's merge takes the provider's guest the web holds** (`connect/guest/merge`, proved by the guest's token issued to
  that web, any confidential web), and a guest's session replaced only by the successor recorded for it
  (`connect/guest/end` answers another `guest_ended`).
- **A guest's promotion runs in the guest's partition as its operation is read back from its wire,** refused before its
  handler where that names another.
- **Guests merging at once, and the sweep, no longer exhaust the identity login's pool:** a finisher decides and reads the
  guest again on its turn's own connection.
- **A passkey's sign-in Identity didn't keep (its count and state) signs no one in,** the guest on the browser kept.
- **A return address held to what the browser reads as this site's:** a control character (a tab, a newline), `/\` or
  `~/` goes home, `/`, where the external login's confirmation answered 500
  ([decision](docs/decisions/a-return-address-the-browser-reads-as-local.md)).
- **A guest's session and its merge are one transition, in the guest's turn:** whatever replaces or discards the browser's
  guest (a handoff, a link, a sign-out, a revocation, a web's link or sign-out through `connect/guest/end`) ends its session
  there first, refused while a merge of it is decided and unresolved, and a merge is decided only while the session that
  carried it holds. A password's second factor, a sign-up by a code and a code's verification hold the guest's turn through
  the code they issue or spend, as a code's send does, so a merge decided after the page first looked leaves the code sent
  before to sign the guest in once it's refused. The password page refuses a guest.

## Levee
- **`LeveeErrors.SessionUnavailable` (`session.unavailable`, 503):** a web's request refused while its session's expired
  token couldn't be refreshed, the session kept.

## Levee.Web
- **A web never writes over, or signs out, a guest the provider hasn't ended:** its guest link's callback, an unbound
  sign-in over a guest, and `SignOut` ask the provider to end the guest's session first, in its turn, and write nothing
  where it's refused (a merge pending, the session signed out in another tab first) or can't be asked; a front-channel
  sign-out leaves a guest's cookie as it is. A refresh answered late keeps its new refresh token, written as the cookie's
  handler writes a sign-in (its ticket store too), and refuses that request (`session.unavailable`).
- **A web's session outlives a refresh the provider can't answer:** past its access token's expiry the request is refused
  (`session.unavailable`) and the cookie kept, never cleared, so a guest, whose cookie is its only credential, goes on
  once its merge is refused, and a person once the provider is back; the web's sign-in path (its GET) goes on as no
  one, so a sign-in carrying a guest's merge still to be answered starts from it, and the refusing page offers it; one
  that comes back to another guest's session kept so writes nothing over it.
- **A sign-in over the provider's guest the web holds merges it,** its challenge bound to the guest as a web-made guest's
  is; an unbound sign-in coming back to a guest held since writes nothing, and a guest's link opened past the recheck
  comes back as that guest. A refresh refused `invalid_client` keeps the session as a provider out of reach does.
- **A web's guest whose merge the app refuses is kept:** the provider answers `guest_refused`, and the web writes no
  cookie and answers its refused sign-in's page (400), the guest's session as it was.
- **Development's sign-in (`MapLeveeDevelopmentSignIn`) holds its return address as every sign-in does:** one with a control
  character goes home.
