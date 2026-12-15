---
bump: patch
---

## Levee.Identity
- **Removing a login or a passkey, or setting, resetting or changing the password, keeps the browser that made the
  change signed in:** removing a login on the Logins page moved the account's stamp and the next page signed that very
  browser out. Removing a passkey on the Passkeys page now moves the stamp too, so it ends the account's other sign-ins
  as removing a login does. Each of these now writes the browser's sign-in again, the same one (its `sid`, when and how
  it was proved, its lifetime, every claim it carried), the stamp alone new, while every other sign-in of the account
  ends. The change is made only while the account's stamp is still the one the request's cookie carried: one another
  browser outdated meanwhile changes nothing and shows its page again ("This page expired"); a sign-in found signed out
  in another tab isn't written back. The Password page's cookie, written again before, now keeps how the sign-in was
  proved (its authentication method claim) and is held to the same rules. Removing a login or passkey the account no
  longer holds moves nothing ([decision](docs/decisions/a-change-to-how-an-account-signs-in-keeps-its-browser.md)).
