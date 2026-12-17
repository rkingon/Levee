---
bump: minor
---

## Upgrading
- **Breaking: a user's consent is mapped by one call** ([a consent mapped by one call](docs/decisions/a-consent-mapped-by-one-call.md)).
  `LeveeConsent.Begin` and the callback-only `MapLeveeConsent(callback, finish[, caller])` are gone (LEVEE253 names each
  call that no longer binds). The form's page, its begin and the callback become one call at the form's path:
  `app.MapLeveeConsent<YourFormPage>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant), "/connections/drive/callback", callback => new ConsentDrive(callback))`
  in a web, a Host's with `LeveeIdentitySession.Scheme, LeveeSignIn.Principal` after it. Delete the begin's
  `MapPost(...).DisableAntiforgery()` route and the form page's own `MapGet`; the begin is the operation the old route
  built, returned from what the route binds. The form's page becomes a `LeveePage<ConsentFormState>` rendering
  `<PostForm To="@State.Connect">` (or, where `State.Connect` is null, a link to `State.Continue`); a Host naming none
  gets Levee's plain form. A second form beginning the same consent is `.Form<YourOtherFormPage>(path, begin)` on the
  first call. A Host's begin and callback take the session's scheme and mapper only: a Host that passed a delegate
  (`Func<HttpContext, Principal?>`) names its cookie's scheme and maps its `ClaimsPrincipal`. A refusal is answered by the
  app's page, which the start requires: a web's `o.Pages.ConsentRefused<YourConsentRefusedPage>()` where it composes (as
  since 0.17), a Host's `services.AddAntiforgery()` or `services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>())`.
- **The form moves to the page's own address:** its begin is a `POST` to the form's path (no `/connect` beneath it), and
  a consent with no `returnUrl` comes back to the form's page, no longer the mount's root.
- **A consent's callback is one literal path of its own:** a template callback (`/vendors/{vendor}/callback`), one under
  a group whose prefix has a parameter, or one two consents map refuses to start; and a begin whose vendor redirect URI
  isn't the callback the call maps answers `NotBegun` 500 with nothing set (logged `ConsentCallbackElsewhere`). The
  callback's path, its cookie and attempts are unchanged, so a consent begun before the deploy finishes after it.
- **The query name `levee-consent-step` is Levee's** on a consent's form page (its same-site step).

## Levee.AspNetCore
- **A consent mapped by one call:** `MapLeveeConsent[<TPage>](path, begin, callback, finish, scheme, caller)` maps the
  form's page, its begin and the callback, returning a `LeveeConsentBuilder` whose `.Form[<TPage>](path, begin)` adds
  another form on the same callback; a convention on it holds for every endpoint it maps. The page's token is minted for
  the session the scheme reads, never a principal an app's group or fallback policy merged in; the begin is checked for
  that session before anything is bound; a browser from another site takes one same-site step so its antiforgery cookie
  is never replaced. Refused as it maps or starts: a begin returning no `IOperation<OAuthConsentRequest>`, an app's page
  without Razor components, no antiforgery, a callback that isn't one literal path of its own.

## Levee.Web
- **A consent mapped by one call:** `MapLeveeConsent<TPage>(path, begin, callback, finish)`, as a Host's, the page's form
  for the signed-in session (its `GET` requires sign-in), its begin 401 for no one signed in before its token is read.

## Levee.Pages
- **`ConsentFormState`:** the state of a consent's form page, `Connect` (the form) or `Continue` (its same-site step).

## Levee.Analyzers
- **LEVEE253, a consent's form, begin and callback are mapped by one call:** a call to the removed `LeveeConsent.Begin`
  or callback-only `MapLeveeConsent` names the one call; LEVEE250's and LEVEE252's fixes name it too.

## Docs
- **[A user's consent](docs/connections.md#a-users-consent):** the browser's side as one call, the form's page, its
  same-site step, the begin's checks, more forms on one callback, and a Host part handing on the Host's page.
