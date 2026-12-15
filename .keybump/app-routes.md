---
bump: major
---

## Upgrading
- **A web that signs in names every page its sign-in answers with, or it doesn't start:** in `AddLeveeWeb(o => {
  o.Pages.SignOut<SignOut>(); o.Pages.SignInFailed<SignInFailed>(); o.Pages.SessionUnavailable<SessionUnavailable>(); })`,
  and `o.Pages.DevelopmentSignIn<DevelopmentSignIn>()` beside Development's sign-in. Each page is a component of the web's,
  `@inherits LeveePage<SignOutState>` (`SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`), in its
  own layout, its forms `<PostForm To="@State.SignOut">`; `dotnet levee generate web` writes all four for a new web, and the
  start's refusal shows the shape. A 0.14 web's document is its `App.razor`, so it has no layout for them (`<Shell>`
  answers RZ10012): the document moves into `Components/Shell.razor`, `@ChildContent` where `<Routes />` was under a
  `[Parameter] public RenderFragment? ChildContent`, and `App.razor` becomes `<Shell><Routes /></Shell>`
  ([deploying](docs/deploying.md#from-014-to-015)). `/_levee/...` answers nothing: the web answers at `/sign-in`, `/sign-out`, `/sign-in/continue`,
  `/guest` and `/live/recheck` unless `o.Paths` moves one, so a link or test that named `/_levee/...` names the web's own
  path ([decision](docs/decisions/an-apps-routes-are-its-own.md)).
- **`LeveeSignIn.SignInPath`, `SignOutPath`, `GuestPath`, `LeveeDevelopmentSignIn.Path` and `LeveeSignInOptions.SignInPath`
  are removed:** `o.Paths.SignIn` and its siblings, plain defaults the app moves, take their place.
- **A return address outside the web's path base is its root:** under `/app`, `returnUrl=/other` (or a dot segment that
  leaves `/app`) goes to `/app/`, as does every fallback that went to `/`; a `Referer` or `HX-Current-URL` outside it is
  never a page to go back to.

## Levee.Web
- **`LeveeWebOptions.Paths` (`LeveeWebPaths`) and `LeveeWebOptions.Pages` (`LeveeWebPages`):** the web's paths (plain
  defaults, each overridable) and pages, in the one block that composes it; `MapLeveeSignIn`, `MapLeveeDevelopmentSignIn`
  and `MapLeveeWeb` refuse to start without the pages they answer with, a path that isn't a literal one of the web's own,
  or one already answered, and a sign-in registered and never mapped is refused too
  ([startup checks](docs/reference/startup-checks.md#webs)).
- **`LeveePage<TState>`, `SignOutState`, `SignInFailedState`, `SessionUnavailableState`, `DevelopmentSignInState`,
  `PostTarget` and `<PostForm>`:** a page Levee's sign-in answers with is the app's component, given its links, trace id and
  each form's action and antiforgery token. A page of links alone never replaces the browser's antiforgery cookie.
- **The sign-in's and sign-out's same-site steps show nothing:** a refresh to the web's own path; a sign-out step that didn't
  hold is the app's sign-out page offering it as a link.

## Levee.Cli
- **`levee new` and `generate web` write the web's sign-in pages:** `AddLeveeWeb(o => ...)` naming `SignOut.razor`,
  `SignInFailed.razor`, `SessionUnavailable.razor` (and `DevelopmentSignIn.razor`) in the web's `Components`, each inside
  `Shell.razor`, the document `App.razor` now renders.

## Docs
- **An app owns every URL and every page its people see,** in the principles and AGENTS.md: a web's pages are its own
  components (the web guide's [A page Levee's sign-in answers with](docs/web.md#a-page-levees-sign-in-answers-with));
  Levee.Identity's are still the provider Host's defaults, each replaced by a page of the Host's at its path, until 0.17.0
  makes them the app's components ([decision](docs/decisions/an-identity-page-the-apps-own-component.md)).
