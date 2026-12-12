---
bump: patch
---

## Levee.Identity
- **A mailbox not in ASCII (`ασ@example.test`) can be sent a code:** the sign-in and account pages' email fields are text
  with the email keyboard and autofill (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser
  refuse the address before the server, which takes it, saw it.
