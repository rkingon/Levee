---
bump: patch
---

## Upgrading
- **In Development, Levee.Web's cookies are named for the checkout:** a browser signed into a web under 0.17.1 in
  Development signs in again once there, and a guest it held there starts afresh. Nothing outside Development changes.

## Levee.Identity.Host
- **The dev sign-in page's form reaches the web's callback:** under `dotnet levee dev`, where the web runs on another port
  than the Host, Chromium and WebKit blocked the sign-in's last redirect, to the web's callback, by the page's
  `form-action 'self'`, leaving the browser on the page; the page now names that callback's origin too, where the web's
  confidential client is registered with it on this machine (never a third party's) ([decision](docs/decisions/the-dev-sign-in-page-reaches-the-webs-callback.md)).

## Levee.Web
- **Two checkouts of one app on localhost keep their own sessions:** in Development every cookie Levee.Web names carries
  the checkout (its content root's hash) after the web's name, so one checkout's web no longer clears the other's session
  credential as one it can't open, nor overwrites its antiforgery or Development sign-in cookie. A name the app sets keeps
  it, but an antiforgery name under ASP.NET's own `.AspNetCore.Antiforgery.` prefix, which Levee names as before ([decision](docs/decisions/a-webs-cookies-per-checkout-in-development.md)).

## Docs
- **Ending a web's session from the app's own code:** `HttpContext.SignOutAsync` of the session's scheme ends the session
  the store keeps, its refresh token revoked, sending the browser through no provider's sign-out;
  `LeveeSignIn.SignOut(returnUrl)` where it can be the answer; deleting the cookie ends nothing ([Webs](docs/web.md#in-production),
  [decision](docs/decisions/an-apps-own-end-of-a-web-session.md)).
