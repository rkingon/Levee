---
status: built
release: 0.17.0
from: the maintainer
supersedes: sign-in-pages-replaced-by-the-app
---

# Sign-in's pages are the app's own components

Built: every page Levee.Identity.Host renders (Login, Code, Register, Passkeys, Password, ExternalLogin, Logins, Logout,
Lockout, AccessDenied, SignedOut, Consent, Consents, Device and ProviderError) is the app's to render, named where the
Host composes sign-in (`AddLeveeIdentity(..., o => o.Pages.Login<SignIn>())`, `T : LeveePage<LoginState>`). Levee keeps
every handler, route, authorization and header; after a page's handler runs, its rendering is the app's component, given
what the page says and each form as a `PostTarget` (its action, its antiforgery token, the fields its handler reads back),
which `<PostForm>` renders around the app's own inputs. A passkey's form carries its ceremony, `<PasskeyScript />` runs
it. A page the app doesn't name stays Levee's plain one, restyled by the layout at its path. `LeveePage<TState>`,
`PostTarget` and `<PostForm>` move from Levee.Web to Levee.Pages, keeping their namespace, so a Host writes them without
Levee.Web's build ([Sign-in](../sign-in.md#a-page-of-the-apps-own)).

**Why:** an app owns every page its people see. The shape is a web's own (`o.Pages`, `LeveePage<TState>`, `<PostForm>`),
so an agent writes a sign-in page the way it writes a sign-out page. Levee's pages stay the defaults, unlike a web's,
which has none: a Host with no pages of its own must keep signing people in, and fifteen required pages would be every
Host's first afternoon. The handlers stay Levee's and unchanged, so the guest, consent and external-login flows they hold
are what they were; only what renders after them changes, and only where the app named a page.

**Not taken:**
- Public page models an app's own Razor Page inherits: thirteen constructors of internal services made public, and an
  app's copy of a handler would be a second sign-in.
- Every page required, as a web's are: no Host would start without fifteen components of its own.
- Levee's own pages rewritten as components reading the same state: a rewrite of every stabilised page for coverage the
  app's components already give.
- Levee.Web referenced by Identity.Host, or the page types in core: the first runs a web's analyzers and build on a Host
  (a layout of its own at the layout's path is refused as a view), the second puts ASP.NET Core in core.
