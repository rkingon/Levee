---
bump: major
---

## Upgrading
- **A web that maps a consent's callback names the page a refusal answers with:** `MapLeveeConsent` doesn't start until
  `AddLeveeWeb(o => o.Pages.ConsentRefused<YourPage>())` names one (`@inherits LeveePage<ConsentRefusedState>`). Mark the
  begin's route `.DisableAntiforgery()`: the begin checks the form's token itself, and the web's own check would answer an
  expired form before it, never on that page
  ([decision](docs/decisions/a-consents-refusal-is-the-apps-page.md); [deploying](docs/deploying.md#from-016-to-017)).

## Levee.Pages
- **`ConsentRefusedState` and `ConsentRefusal`:** a consent's refusal as the app's page says it: why (`SignInRequired`,
  `FormExpired`, `NotBegun`, `NotThisBrowsers`, `NotFinished`), the way back (`Back`), whether the same address may finish
  yet (`Retryable`) and the trace; never the callback's code or state.

## Levee.Web
- **`LeveeWebPages.ConsentRefused<TPage>()`:** each refusal of a consent's begin or callback a browser reads is the web's
  page, at the refusal's status, `no-store` and `Referrer-Policy: no-referrer`; a request that doesn't ask for HTML gets
  the plain text it had.

## Levee.AspNetCore
- **`AddLeveeHostPages(o => o.ConsentRefused<TPage>())`:** a Host part's consent refusal is its own page, as a web's is;
  one that names none keeps Levee's plain text. Levee.AspNetCore references Levee.Pages.

## Docs
- [A user's consent](docs/connections.md#a-users-consent): the refusal's page, in a web and a Host; the begin's route
  marked `.DisableAntiforgery()`. The every-route decision's last "Not yet" is built for a consent, the dev picker kept
  Levee's.
