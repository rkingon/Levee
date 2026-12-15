---
bump: major
---

## Upgrading
- **A web over a session store of its own declares that its provider ends what a revoked refresh token rotated into:**
  `AddLeveeSignIn(builder.Configuration, o => o.ProviderRevokesRotatedTokens = true)`, once its revocation endpoint is
  confirmed to end a token's family (RFC 9700 §4.14.2), or it never rotates one; without it the web refuses to start. A web
  over Levee.Identity changes nothing.
- **The provider's own cookie is no longer renewed:** a person's sign-in at the provider lasts its cookie's lifetime (14 days
  unless the app sets Identity's application cookie otherwise), however often its pages are used.

## Levee.Web
- **`LeveeSignInOptions.ProviderRevokesRotatedTokens`:** required over a store of the web's own. A refresh's claim keeps its
  record listed for every replica's revoker; a claim no one published (its replica stopped, its answer lost) has the token it
  refreshed revoked, with or without the browser, and so does a session that ends while its refresh is claimed. A successor
  answered after another replica took its claim as abandoned is never published, and is revoked too
  ([decision](docs/decisions/a-webs-session-kept-behind-a-credential.md)).
- **A token to revoke is forgotten only once the provider acknowledges it:** a provider whose discovery names no revocation
  endpoint keeps it, logged at Error, where it was dropped unasked.
- **A record a replica can't open yet is written over by no sign-out:** one whose key ring isn't refreshed refuses the
  sign-out (`session.unavailable`), as it does a sign-in over a record holding tokens to revoke, where it wrote a fresh record
  over it and dropped what it held; an unpresented successor it can't open is no longer read as ended.
- **A guest's sign-out never goes to the provider's sign-out:** no guest holds a sign-in in the browser there, so a person
  signed in at the provider since is left signed in and asked nothing; one the provider started went there too.
- **A sign-in refused because the browser's work went to whoever signed in before (`guest_moved`) names both ways on:** finish
  signing in as them, or sign out, from `GET /sign-out` (`o.Paths.SignOut`), a page of the web's whose form posts the sign-out (one same-site
  step first where the browser's antiforgery cookie didn't come, so it's never replaced). The page a form or a guest's start
  is answered while such a sign-in is outstanding offers the sign-out too. `POST /sign-out` is anonymous-allowed, so an
  app's fallback authorization policy never sends a browser that's no one back into the refused sign-in.

## Levee.Identity
- **The check of a person's provider cookie against their security stamp writes no cookie:** a stale one signs no one in and is
  left, where Identity's validator deleted it, and a good one isn't renewed. Either write, answered after another tab's
  sign-in, deleted that sign-in's cookie or wrote the older one back over it.
