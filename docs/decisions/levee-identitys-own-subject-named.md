---
status: built
release: 0.20.0
from: a trial
---

# Levee.Identity's own operations' subject, named by a constant

Built: `IdentitySender.Subject` (`levee.identity`), in Levee beside `InvitationSender.Subject` and
`WebhookSender.Subject`: the subject of the system principal Levee.Identity sends the app's operations as. The access
policy grants sign-in's operations to `SystemPrincipal { Subject: IdentitySender.Subject }`, and a test sends them as
`new SystemPrincipal(IdentitySender.Subject)` ([Sign-in](../sign-in.md#you-write)).

**Why:** every app on Levee.Identity writes that subject into its policy, and a typo of a string compiles and denies sign-in
at run time; a constant fails the build instead. It's core's, not Levee.Identity.Host's, since the policy is in Composition,
which references no Host side.
