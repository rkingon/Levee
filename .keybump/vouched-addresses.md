---
bump: minor
---

## Levee.Identity
- **`o.SignIn.ExternalLogins().EmailVouchedBy("<scheme>", login => ...)`:** an external login's provider the app trusts
  vouches for an email an invitation matches (`IVerifiedAddresses`), and for nothing else: it never finds, signs into or
  links an account, and it isn't the account's confirmed address. The provider's last answer is kept on its login's row,
  removed with it, replaced only by a later one, and judged by the app's delegate each time an invitation is matched. A
  scheme it names that the sign-in page doesn't offer refuses the Host's start
  ([decision](docs/decisions/a-providers-vouched-email-matches-an-invitation.md)).
- **`LeveeIdentitySetup.MigrateAsync` adds `identity.levee_login_evidence`**, where those answers are kept.

## Docs
- **Sign-in: an invitation accepted by an email a trusted provider vouches for**, with Google's example
  ([sign-in](docs/sign-in.md#an-invitations-first-sign-in)).
