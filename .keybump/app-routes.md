---
bump: major
---

## Upgrading
- **A web names every path Levee maps for it, and every page its sign-in answers with, or it doesn't start:** in
  `AddLeveeWeb(o => { o.Paths.SignIn = "/sign-in"; o.Paths.SignOut = "/sign-out"; o.Paths.Continue = "/sign-in/continue";
  o.Paths.Guest = "/guest"; o.Paths.LiveRecheck = "/live/recheck"; o.Pages.SignOut<SignOut>(); o.Pages.SignInFailed<SignInFailed>();
  o.Pages.SessionUnavailable<SessionUnavailable>(); })`, and `o.Pages.DevelopmentSignIn<DevelopmentSignIn>()` beside
  Development's sign-in; a public web names `o.Paths.LiveRecheck` alone. Each page is a component of the web's,
  `@inherits LeveePage<SignOutState>` (`SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`), in its
  own layout, its forms `<PostForm To="@State.SignOut">`; `dotnet levee generate web` writes all four, and the start's
  refusal shows the block. `/_levee/...` answers nothing: a link or test that named it names the web's own path
  ([decision](docs/decisions/an-apps-routes-are-its-own.md)).
- **`LeveeSignIn.SignInPath`, `SignOutPath`, `GuestPath`, `LeveeDevelopmentSignIn.Path` and `LeveeSignInOptions.SignInPath`
  are removed:** `o.Paths.SignIn` and its siblings take their place.
- **A return address outside the web's path base is its root:** under `/app`, `returnUrl=/other` (or a dot segment that
  leaves `/app`) goes to `/app/`, as does every fallback that went to `/`; a `Referer` or `HX-Current-URL` outside it is
  never a page to go back to.

## Levee.Web
- **`LeveeWebOptions.Paths` (`LeveeWebPaths`) and `LeveeWebOptions.Pages` (`LeveeWebPages`):** the web's paths and pages, in
  the one block that composes it; `MapLeveeSignIn`, `MapLeveeDevelopmentSignIn` and `MapLeveeWeb` refuse to start without
  what they answer at, a path that isn't a literal one of the web's own, or one already answered, and a sign-in registered
  and never mapped is refused too ([startup checks](docs/reference/startup-checks.md#webs)).
- **`LeveePage<TState>`, `SignOutState`, `SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`,
  `PostTarget` and `<PostForm>`:** a page Levee's sign-in answers with is the app's component, given its links, trace id and
  each form's action and antiforgery token. A page of links alone never replaces the browser's antiforgery cookie.
- **The sign-in's and sign-out's same-site steps show nothing:** a refresh to the web's own path; a sign-out step that didn't
  hold is the app's sign-out page offering it as a link.

## Levee.Cli
- **`levee new` and `generate web` write the web's paths and pages:** `AddLeveeWeb(o => ...)` with `/sign-in`, `/sign-out`,
  `/sign-in/continue`, `/guest` and `/live/recheck`, and `SignOut.razor`, `SignInFailed.razor`, `SessionUnavailable.razor`
  (and `DevelopmentSignIn.razor`) in the web's `Components`, each inside `Shell.razor`, the document `App.razor` now renders.

## Docs
- **An app owns every URL and every page its people see,** in the principles and AGENTS.md; the web guide's
  [A page Levee's sign-in answers with](docs/web.md#a-page-levees-sign-in-answers-with).
