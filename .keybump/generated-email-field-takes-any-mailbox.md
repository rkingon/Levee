---
bump: patch
---

## Levee.Cli
- **`dotnet levee generate form` writes an email field (`Format = "email"`) as text with the email keyboard and
  autofill** (`inputmode="email" autocomplete="email"`), where `type="email"` had the browser refuse a mailbox not in
  ASCII before the app saw it, so a form takes the same mailboxes sign-in does. A form already generated keeps its field.
