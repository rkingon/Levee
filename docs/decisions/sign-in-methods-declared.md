---
status: built
release: 0.8.0
from: the maintainer
---

# Sign-in without passwords: passkeys and a code, and no password field anywhere

Built: each sign-in method is the app's declared choice, none privileged. `AddLeveeIdentity(..., o => o.SignIn.Passkeys()
.EmailCodes(...).SmsCodes(...).Passwords().ExternalLogins())` composes only what's declared: its pages, its handlers, its
token providers, what it writes. The store is the same in every app (Identity's schema, Levee's codes and guests), so "no
table" for an undeclared method means nothing composed and nothing written, and for passwords it's held: with passwords
undeclared, the composed hasher refuses to hash or verify one, so no password's hash is ever stored or honored. The default
UI is Levee's own Razor pages (Identity's default UI is password-first throughout), each routed only where a declared
method needs it, sharing one layout an app restyles at its path.

**Why:** many apps never use passwords, and Identity's pages assumed them: its login, its register, its manage pages all
show a password field, and its store hashes whatever a call sets. Migrations that varied per app would split the Tool from
the Host it migrates for, so the schema stays one and what's declared decides what's put in it.
