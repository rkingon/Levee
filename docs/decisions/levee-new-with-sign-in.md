---
status: built
release: 0.20.0
from: a trial
---

# `dotnet levee new` that scaffolds sign-in with Levee.Identity

Built: `dotnet levee new --sign-in` writes sign-in's wiring, the same in every app: `Levee.Identity` where the context is
declared and `Levee.Identity.Host` in the Host and the Tool; the Host signing people in by an emailed code, its caller
`LeveeSignIn.Principal`; the policy's grant of sign-in's access to `IdentitySender.Subject` alone, and its tests; the
fixture's store; the Tool's store, checked, migrated and granted, and each web's client from `Identity:Webs:<Web>`; and each
web signing in through the Host, its Development client written for it and for the Tool alike, by `new --web` or by
`generate web` after ([Sign-in](../sign-in.md#from-the-scaffold)). It implies the Tool. The app's two choices are stubs that
refuse until they're written: the code's delivery (`sign_in.delivery_unwired`) and who signs into which web (no one).

**Why:** the seven steps from the scaffold repeat in every app that picks Levee.Identity, and agents got them wrong; none of
them is the app's to decide. What is the app's stays its own, and the stubs say so by refusing: a delivery that pretended to
send, or a decision that admitted everyone, would be a default that ships unnoticed. One method only, an emailed code, since
it's the one that needs nothing else; passwords, passkeys, guests and external logins are the app's to add on `o.SignIn`.
