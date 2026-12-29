---
bump: minor
---

## Levee.Cli
- **`dotnet levee generate emails`, and `new --emails`:** the app's emails as Razor components, on
  [Mailboat](https://github.com/rkingon/mailboat): `src/<App>.Emails` with a layout, a stylesheet and a first email (the
  sign-in code where a Host serves sign-in), its renderer registered by the Adapter project, a unit test holding each
  email to its accepted snapshot, and Mailboat's packages and tool pinned. The app references Mailboat itself; no package
  of Levee's does.
- `new`'s questions ask about emails, after sign-in, and the sign-in code's stub names the command.

## Docs
- [An email's templates](https://github.com/rkingon/Levee/blob/main/docs/providers.md#an-emails-templates), and its need in the brief.
