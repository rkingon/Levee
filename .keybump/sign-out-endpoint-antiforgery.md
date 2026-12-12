---
bump: patch
---

## Docs
- **[`LeveeSignIn.SignOut`](docs/web.md#signing-in) and antiforgery:** the result checks no token itself, but the web
  checks the page's on the app's endpoint as on any post, so a form posting to it carries one; a GET that signs out
  whoever asks is still logout CSRF.
