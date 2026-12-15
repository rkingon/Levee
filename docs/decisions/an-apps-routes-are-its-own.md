---
status: built
release: next
from: the maintainer
supersedes: the-apps-sign-in-path
---

# An app's routes are its own

Built: Levee.Web maps no path of its own and renders no page a person reads. Every path it maps is named where the web
composes, in one block, `AddLeveeWeb(o => ...)`: `o.Paths.SignIn`, `SignOut`, `Continue` (a sign-in's same-site step),
`Guest` and `LiveRecheck`, with no default; `MapLeveeSignIn`, `MapLeveeDevelopmentSignIn` and `MapLeveeWeb` read them
there and refuse to start without the ones they answer at, with one that isn't a literal path of the web's own (a query,
a route template, a dot segment, a trailing slash, the root) or one another answers already (another of them, the OpenID
Connect handler's callbacks), each refusal showing the block; a sign-in registered and never mapped is refused at start
too. Every page on the way is the web's own component, named in the same block and rendered in its own layout:
`o.Pages.SignOut<T>()`, `SignInFailed<T>()`, `SessionUnavailable<T>()` and, beside Development's sign-in,
`DevelopmentSignIn<T>()`, each `@inherits LeveePage<TState>`, the compiler holding the page to its state. Levee gives it
what to say (its links, under the path base; the trace id; whether a sign-in was refused or the provider failed) and
each form's action and antiforgery token, which `<PostForm To="...">` renders around the web's own fields; a page of
links alone never replaces the browser's antiforgery cookie, so a callback from another site leaves the browser who it
was to its guest. The same-site steps a sign-in and a sign-out take, a refresh with nothing to read, stay Levee's, at the
web's paths. A return address, a form's `Referer` and htmx's `HX-Current-URL` are held to the web's path base, a dot
segment refused, and every fallback is the web's own root under it. `levee new` and `generate web` write the block with
`/sign-in`, `/sign-out`, `/sign-in/continue`, `/guest` and `/live/recheck`, and each page in the web's `Components`
inside its `Shell`, the document every page shares. `LeveeSignIn.SignInPath`, `SignOutPath`, `GuestPath`,
`LeveeDevelopmentSignIn.Path` and `LeveeSignInOptions.SignInPath` are gone. The provider Host's own pages
(`/Identity/Account/*`, `connect/*`) are ASP.NET Identity's and OpenIddict's, and `/signin-oidc` is the OpenID Connect
handler's: none is Levee.Web's.

**Why:** an app owns every URL and every page its people see. `/_levee/...` in the address bar and an unstyled page in the
middle of a sign-in were Levee's, in the app's name; a path named in one block where the web composes, and a page that's
the web's own component, leave nothing of Levee's to see. A path is required, not defaulted, so an agent writes the
block every web converges on and a reviewer reads every address the web answers in one place. No rule refuses a
hand-written `/_levee/...`: nothing answers it, so the first test or click shows it, and an app's link to its own path
can't be judged against options the build doesn't see.
