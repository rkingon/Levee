---
bump: patch
---

## Upgrading
- **A right password no longer ends the count of wrong tries before its code:** where a code follows the password
  (`Passwords(secondFactor: true)`), the wrong passwords and codes before it count towards lockout until the code is
  proved. Until every replica runs 0.20, what a step answered by a 0.19 replica checks is 0.19's: its password step ends
  the count, and a code it redeems is checked against the account as the page found it, not bound to the account as the
  password proved it, and its wrong guess counted only if the browser waits.

## Levee.Identity.Host
- **A password's emailed or texted code is bound to the account as the password proved it**, as an authenticator's is: spent
  only while the account still holds the security stamp the password proved and isn't locked out, so a code entered as the
  account changes or locks signs no one in, and a wrong one counts only against the account as it was.
- **Every wrong password and code counts towards lockout:** in one statement, so two at once both count, and whether or
  not the browser waits for the answer, at a first-party client's verification too. The count ends with the sign-in, once
  every factor it asks is proved (the password alone, or the password and then its code) and nothing else refuses it.
