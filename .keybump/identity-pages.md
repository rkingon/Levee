---
bump: major
---

## Upgrading
- **A Razor Page of the app's at a sign-in page's area path is no longer the way to replace one:** it still answers, its
  handlers its own, but `o.Pages.Login<SignIn>()` (each page's, `T : LeveePage<LoginState>`) renders the app's component
  with Levee's handlers behind it; remove the Razor Page when its page moves to `o.Pages`
  ([decision](docs/decisions/sign-in-pages-are-the-apps-components.md); [deploying](docs/deploying.md#from-016-to-017)).
- **`LeveePage<TState>`, `PostTarget` and `<PostForm>` ship in Levee.Pages:** same namespace (`Levee.Web`), and a web gets
  them through Levee.Web, so its pages compile as they were ([deploying](docs/deploying.md#from-016-to-017)).
- **Every sign-in page is sent with `Referrer-Policy: no-referrer`,** Levee's or the app's, and so is the provider's error
  page; a page's links never carry its address, a return address or a code's flow in it, to another site ([deploying](docs/deploying.md#from-016-to-017)).

## Levee.Identity.Host
- **`LeveeIdentityOptions.Pages` (`LeveeIdentityPageComponents`):** each sign-in page the app renders itself, its own
  component given what the page says (`LoginState`, `CodeState`, `RegisterState`, `PasskeysState`, `PasswordState`,
  `ExternalLoginState`, `LoginsState`, `LogoutState`, `LockoutState`, `AccessDeniedState`, `SignedOutState`,
  `ConsentState`, `ConsentsState`, `DeviceState`, `ProviderErrorState`) and each form as a `PostTarget`; `<PasskeyScript />`
  runs a passkey's ceremony from anywhere on the page. A page not named is Levee's plain one.
- **A consent's answer leaves out the antiforgery token under the name the Host configured,** not only the default's, when
  it's compared with the request it answers and when an expired sign-in sends it back to sign in.

## Levee.Pages
- **New:** `LeveePage<TState>`, `PostTarget` and `<PostForm>`, the page a person reads as the app's own component, shared by
  Levee.Web's sign-in and Levee.Identity.Host's pages without either's build.

## Levee.Analyzers
- **A web may reference Levee.Pages** (LEVEE008), which Levee.Web brings.

## Docs
- [A page of the app's own](docs/sign-in.md#a-page-of-the-apps-own) in Sign-in.
