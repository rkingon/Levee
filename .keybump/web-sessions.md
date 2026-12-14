---
bump: minor
---

## Upgrading
- **A web's session is kept in a session store, the browser holding a credential for it:** a cookie per session,
  `.Levee.Session.<app>.<label>`, written once as the session begins; the ticket and its refresh token's rotation are the
  store's, and every update to them (a renewal, a sign-out, `LeveeSignIn.SignOut`, the end of a session whose refresh was
  refused, a sign-in over it) is conditional on the session the request read. A response the browser receives late no
  longer writes over or deletes a later session: a second tab's sign-out of a guest, delivered after the browser started
  another guest, ends nothing of it, and a renewal delivered late writes nothing
  ([a web's session kept behind a credential](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **A web over Levee.Identity keeps its sessions there, with nothing configured.** Identity's schema gains
  `identity.levee_web_sessions` and `identity.levee_web_refreshes` (the Identity store's migration `WebSessions`, applied as
  its other migrations are): upgrade and migrate the Host before its webs. Each signed-in request reads its session from the
  Host's provider, the web's client authenticated, and is refused 503 `session.unavailable`, its credential kept, while the
  provider can't be asked, even a page that calls the platform for nothing.
- **A web over another provider registers its session store** before it signs anyone in:
  `builder.Services.AddSingleton<IWebSessionStore, YourStore>()`, over anything its replicas share with an atomic
  compare-and-swap. Without one its sign-ins fail, logged at Error with the fix. There a refresh token goes to the provider
  from one replica at a time, and one whose answer may have been lost is never sent again: the session holds while its
  access token does, then ends.
- **A browser's 0.14 session keeps signing in:** its whole cookie (`.Levee.SignIn.<app>`, and a pending merge's
  `.Levee.GuestMerge.<app>`) moves into the store at its first request, once, and is deleted; keep a proxy's raised header
  limit ([Deploying](docs/deploying.md#every-replica)) for a session's lifetime after the upgrade, then it's no longer
  needed. Every replica of a web runs this release.
- **A refused refresh is asked once,** where it was asked again a moment later: Levee.Identity answers a web's refresh
  token presented again for its session alike, so two replicas at once keep one session, and over another provider one
  replica at a time sends it.
- **A form that starts a guest carries a key:** render `<GuestKey />` inside a plain form that posts to the endpoint calling
  `SignInAsGuestAsync`, beside `<AntiforgeryToken />` (an `HxForm` carries one already). A start without one is refused 400
  `guest.key_missing`, logged at Error with the fix, and nothing is made; so is one with no antiforgery cookie (an endpoint
  with `DisableAntiforgery()`), which the key is tied to. The form sent again from the same browser after its answer was
  lost is the guest it made again, never a second guest; send the guest's first write under the same key
  (`GuestKey.Field`) to make it once too.
- **A browser holding a session that isn't live gets its guest on the second try:** once it signed out, or its session
  ended, in this browser session, its next guest start answers `guest.unavailable` with a credential reserved for the
  guest; the form sent again makes the guest in it. A sign-in's answer the browser receives late (or never) no longer
  takes a guest's work, or signs a signed-out guest back in: the late session is retired.
- **The provider's front-channel sign-out of a person signs the browser out** (no one from then) where it was answered as a
  session that ended, sending the next page to sign in again.
- **A 0.14 session whose provider sends no `sid` keeps signing in:** imported under its key in the app's ticket store, else
  its identity token's `jti`; one with neither whose renewal arrives after its original was imported (or a sign-in no claim
  tells from another) signs in afresh.
- **A sign-in's callback writes only over the session its challenge began from:** one that comes back to a browser
  holding another session since (another tab's sign-in, a sign-out, another guest), a person's included, writes nothing,
  its page offering to try again.

## Levee.Web
- **`IWebSessionStore` and `WebSessionRecord`:** where a web keeps its browsers' sessions, read and written only over the
  version read, atomically; registered by the app for a provider other than Levee.Identity.
- **`GuestKey`:** the key a plain form that starts a guest carries, fresh as its page renders, so the form sent again gets
  the same guest; `GuestKey.Field` names the field an endpoint reads it from.
- **A sign-out revokes the refresh token of the ticket it cleared,** a refresh its own request made first included, and a
  refresh answered after the browser signed out revokes the token it was answered.
- **A refresh its requests share claims, asks the provider and publishes on its own,** within its claim, so a request that
  stops waiting loses nothing the provider answered.
- **A web's session cookies are its by their exact name:** a web whose name extends another's on one path never opens or
  deletes the other's.

## Levee
- **`LeveeErrors.GuestKeyMissing` (`guest.key_missing`, 400):** a guest start whose request carries no form key.

## Levee.Identity
- **`connect/web/session` and `connect/web/session/write`:** a confidential client's sessions, each under a key of its
  own, written only over the version read; its secret checked against the registration as it is on every call.
- **A web's refresh naming its session (`levee_session`) is answered alike** however often its refresh token is presented,
  the redemption and its answer committed together in the session's turn; one two refreshes behind is answered
  `levee_session_moved`, revoking nothing.

## Levee.Testing
- **`LeveeWebSession.CookieAsync`'s session is whole in its cookie,** read as it is with no provider and no store, as before.
