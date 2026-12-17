---
status: built
release: 0.17.0
from: the maintainer
---

# A consent's refusal is the app's page

Built: every refusal a person reads in a user's consent (the begin's form that expired, no one signed in for it, the
begin or the finish operation refusing, a callback this browser didn't begin or whose attempt ended) is the app's
component, `T : LeveePage<ConsentRefusedState>`, rendered at the refusal's status. The state says why (`Refusal`), where
to go on (`Back`: the return the begin was given, held beneath the mount, else the mount's root), whether the same address
may finish yet (`Retryable`, a callback whose attempt was kept), and the trace; never the callback's code or state, nor
what the operation said. It's sent `no-store` and `Referrer-Policy: no-referrer`, and leaves the browser's antiforgery
cookie as it was. A web names it with the rest of its pages, `AddLeveeWeb(o => o.Pages.ConsentRefused<T>())`, and
`MapLeveeConsent` refuses to start without it; a Host part names it in Levee.AspNetCore,
`services.AddLeveeHostPages(o => o.ConsentRefused<T>())`, and answers Levee's plain text where it names none. A request
that doesn't ask for HTML gets the status and the plain text it had. A web's begin route is marked `.DisableAntiforgery()`:
the begin checks the form's token itself, for the caller it sends as, and the web's own check would answer an expired
form first ([a user's consent](../connections.md#a-users-consent)).

**Why:** a page a person sees is the app's, in its layout; the consent's refusals were the last of Levee's own text a
person met outside development. The shape is a web's (`o.Pages`, `LeveePage<TState>`), one state for a web and a Host,
since the same refusal comes from the same code in both. Required in a web, as each of its pages is; optional in a Host,
as Levee.Identity.Host's pages are ([sign-in's pages](sign-in-pages-are-the-apps-components.md)): a Host with no web may
render no component at all (its consent form a string), and requiring one would bring Razor components into every Host
that takes a consent. Named in Levee.AspNetCore, where the Host maps the consent, so a Host whose browsers sign in some
other way than Levee.Identity names it as well.

**Not taken:**
- A redirect to a page of the app's: the refusal's status (400, 401, 503) would be a 302's, and a callback this browser
  didn't begin has no return to go to. The redirect-style steps stay Levee's: to the vendor, and back after a finish or
  the vendor's own refusal.
- The Host's page named in `AddLeveeIdentity`'s `o.Pages`: a Host on a sign-in of its own couldn't name it, and the
  consent isn't Levee.Identity's.
- A link to try the callback again: it would carry the code onto the page; `Retryable` says a reload may finish it.
- The begin's route marked by Levee: `LeveeConsent.Begin` is the app's endpoint's result, which sees no mapping; leaving
  `.DisableAntiforgery()` out lets nothing through (the web's check still refuses), it only loses the page.

Built since: the form's page, the begin and the callback are mapped by one call, the begin marked and its token checked for the
session by Levee, and the callback a literal path the begin holds the redirect URI to; `LeveeConsent.Begin` is gone
([a consent mapped by one call](a-consent-mapped-by-one-call.md)).
