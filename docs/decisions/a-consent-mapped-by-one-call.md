---
status: built
release: 0.18.0
from: a trial
---

# A consent's form, begin and callback mapped by one call

Built: a user's consent at a vendor is mapped by one call, in a web (`Levee.Web`) and a Host part (`Levee.AspNetCore`)
alike: `MapLeveeConsent<TPage>(path, begin, callback, finish)`, a Host's with the session's scheme and mapper after it
(`LeveeIdentitySession.Scheme, LeveeSignIn.Principal`). It maps, at the app's own paths under its mount, the form's page
(`GET path`), the begin (`POST path`) and the vendor's callback (`GET callback`)
([a user's consent](../connections.md#a-users-consent)).

- **The form's page is the app's component, named where it's mapped:** `TPage : LeveePage<ConsentFormState>`, given the
  form (`Connect`, a `PostTarget` whose action is the page's own address as the browser reads it and whose token is for
  the session the begin acts for), rendered in the app's layout. A Host part takes the Host's page as a type parameter of
  its own and hands it on. A Host that names none gets Levee's plain form; a web has no default, as it has none for any
  page. The refusal's page stays one page for every consent (`o.Pages.ConsentRefused<T>()`, `AddLeveeHostPages`).
- **The form is minted for the session alone:** in a Host, the page is authorized for the scheme and its token minted for
  the principal that scheme reads, never one an app's group or fallback policy merged in; no one signed in is sent to that
  scheme's sign-in.
- **A browser from another site takes one same-site step:** its Strict antiforgery cookie isn't sent, and a token minted
  then would replace every other open form's. The page refreshes to itself once, its query marked
  `levee-consent-step` (reserved), proven by a nonce in a Strict cookie; a step that didn't hold is the page with a link
  and no form (`Continue`).
- **The begin is held before anything is bound:** no session is 401, a token that doesn't hold for the session 400, both
  the app's page, ahead of the request's binding and the host's own antiforgery (Levee marks the route). The connect
  operation is what the begin returns from what the request binds, as a public API's route returns its operation. It comes
  back to `?returnUrl=`, else the form's page, beneath the mount.
- **The callback is a literal path, held to the redirect URI:** the begin refuses a vendor's redirect URI that isn't the
  callback the call maps (nothing set, `NotBegun` 500, logged `ConsentCallbackElsewhere`), and the app refuses to start
  with a callback that isn't a literal path, or one two consents map. More forms beginning the same consent hang beneath
  the one callback, `.Form<TPage>(path, begin)`; a convention added to what the call returns holds for each endpoint.
- **The shape before goes:** `LeveeConsent.Begin` and the callback-only `MapLeveeConsent` are removed; a call to either is
  named by LEVEE253, with the one call as its Fix.

**Why:** every app that takes a consent wrote the same begin and callback and only its form differed, and each piece it
wrote was a place to get wrong: a begin route left to the host's antiforgery (an expired form never reached the app's
page; a begin binding its form was checked against the bearer scheme's no one), a form page that didn't require the
session (its token held for no one), a return built by hand from the path base. The form is the app's page, so the page is
named where it's mapped: an app with two vendors words each form for its own, at a path it chooses, under its layout.

**Not taken:**
- **The form's page named once in `o.Pages` or `AddLeveeHostPages`:** two vendors' forms would share one wording, and a
  Host part couldn't hand on the Host's choice.
- **`LeveeConsent.Begin` kept beside the one call:** two shapes for one thing; a form elsewhere in the app posts to the
  call's path with its own token and `?returnUrl=`.
- **The begin as `Func<HttpContext, IOperation<…>>`:** the app would read its route values by hand; binding is how a
  public API's routes already build their operation.
- **A callback per form, the cookie naming the form that began it:** one callback endpoint has one set of conventions, and
  a provider has one redirect URI; forms hang beneath it instead.
- **A template callback (`/vendors/{vendor}/callback`):** the begin couldn't hold the vendor's redirect URI to one path,
  and with one finish per callback it bought nothing.
- **Delegate callers in a Host (`Func<HttpContext, Principal?>`):** a delegate could read one cookie while the request's
  user, whom the token is minted for, is another's; a scheme names both.
- **The callback path read from the provider's registered redirect URI:** the mapping doesn't know which provider the
  begin's operation reaches until it runs; the begin checks it then.
