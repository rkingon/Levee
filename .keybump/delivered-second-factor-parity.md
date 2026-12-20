---
bump: patch
---

## Upgrading
- **A right password no longer ends the count of wrong tries before its code:** where a code follows the password
  (`Passwords(secondFactor: true)`), the wrong passwords and codes before it count towards lockout until the code completes
  the sign-in. A 0.19 replica's password step still ends it during the rollout, until every replica runs 0.20.

## Levee.Identity.Host
- **A password's emailed or texted code is bound to the account as the password proved it**, as an authenticator's is: spent
  only while the account still holds the security stamp the password proved and isn't locked out, so a code entered as the
  account changes or locks signs no one in, and a wrong one counts only against the account as it was.
- **Every wrong password and code counts towards lockout:** in one statement, so two at once both count, and whether or
  not the browser waits for the answer. A right password ends the count only when it completes the sign-in; a code that
  follows it ends it as it does.
