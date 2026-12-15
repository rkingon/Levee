---
status: built
release: 0.15.0
from: the maintainer
supersedes: the-apps-sign-in-path
---

# An app's routes are its own

Built: Levee.Web maps no Levee-branded path and renders no page a person reads. Its paths are plain defaults (`/sign-in`,
`/sign-out`, `/sign-in/continue`, `/guest`, `/live/recheck`), each moved in `AddLeveeWeb(o => o.Paths...)`, and a mapping
refuses to start with one that isn't a literal path of the web's own or that another answers. Every page on the way (the
sign-out, a sign-in that didn't finish, a session that couldn't be checked, Development's sign-in) is the web's own
component, named in the same block (`o.Pages.SignOut<T>()`, `T : LeveePage<SignOutState>`) and rendered in its own layout,
Levee giving it its links, trace id and each form's action and token (`<PostForm>`); Levee keeps only the same-site
steps with nothing to read. An endpoint of the app's own mapped at one of those very paths on a method both take (`GET
/sign-in` beside `MapLeveeSignIn()`), at OpenID Connect's callback, or beneath the built assets' prefix (`o.Paths.Assets`, `/dist`, which the app moves when it
serves `/dist` itself) refuses the web's start with where to move it. Return addresses are held to the web's path base. The same check holds the routes 0.17's modules map
([one check for every route Levee maps](one-check-for-every-route-levee-maps.md)). `LeveeSignIn.SignInPath`, `SignOutPath`,
`GuestPath`, `LeveeDevelopmentSignIn.Path` and `LeveeSignInOptions.SignInPath` are gone
([Webs](../web.md#a-page-levees-sign-in-answers-with)).

**Why:** an app owns every URL and every page its people see. `/_levee/...` in the address bar and an unstyled page in
the middle of a sign-in were Levee's, in the app's name; a plain path the app moves where the web composes, and a page
that's the web's own component, leave nothing of Levee's to see. Levee's defaults are plain and overridable: the paths
every web would choose cost an app nothing to keep, and one that conflicts with the app's own is moved in the same
block. A page has no default: what a person reads is the app's to say, in its own layout, and Levee owns only a step
with nothing to read (a meta refresh). Levee.Identity's pages are the provider Host's components the same way, Levee's plain page where it
names none ([that decision](sign-in-pages-are-the-apps-components.md)). No rule refuses a hand-written `/_levee/...`: nothing answers it, so the first
test or click shows it, and an app's link to its own path can't be judged against options the build doesn't see.
