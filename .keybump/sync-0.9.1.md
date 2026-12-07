---
bump: minor
---

## Levee.Identity
- **The app's sign-in decision (`o.SignIn.Decides`) holds 0.9.1's ways in too:** a member's consent to a third-party
  client is asked at the consent and at every token after it, with `SignInAttempt.ThirdParty` set, and admitted only as a
  person, a refusal revoking the consent; a native app's guest grant is asked before a guest starts and at each refresh
  ([decision](docs/decisions/who-signs-into-which-web-is-the-apps.md)).
- **A native app's guest grant carries `sid`,** a new one per grant kept across its refreshes; a delegate's token carries
  none ([decision](docs/decisions/the-session-id-on-a-signed-in-record.md)).
- **A consent in a project is held to the member's role there and their organization's together,** at the consent and at
  each refresh ([decision](docs/decisions/membership-at-a-parents-level.md)).

## Levee.Analyzers
- **LEVEE044 maps staff and delegates side by side,** and refuses a `[SignedIn(Caller.Delegate)]` record taking
  `SessionId`, or a staff record that's an `IDelegatePrincipal`.
