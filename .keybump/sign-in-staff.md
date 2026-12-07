---
bump: minor
---

## Upgrading
- **Deploy this release to every replica before declaring `o.SignIn.Decides`:** an earlier replica's token endpoint makes
  every grant that isn't a guest's a person, a staff session's included.
- **A `[SignedIn]` record that takes `string SessionId` is made only from a token carrying `sid`:** access tokens issued
  before the upgrade carry none, so they're answered 401 until their session's next refresh (a web's within `Recheck`).
  A record without it is made as before.
- **A `switch` over `Caller` meets `Caller.Staff`, and `User.LeveeCaller()` can answer it.**

## Levee
- **`Caller.Staff`:** the platform's own staff, signed in as people are, a token's `levee_caller` of `staff`, mapped to
  the app's `[SignedIn(Caller.Staff)]` record: no member, holding no membership, granted by the access policy, recorded as
  an operator. See [Sign-in](docs/sign-in.md#staff-and-who-signs-into-which-web).
- **`SignInAs`:** what the app's sign-in decision answers: `Person`, `Staff`, `Guest` or `Refused`.
- **`LeveeClaims.SessionId` (`sid`):** the provider's sign-in a person's, staff's or guest's token came from, which their
  record may take as `string SessionId`.

## Levee.Identity
- **`o.SignIn.Decides(attempt => new <YourDecision>(...))`:** who signs into which client, as what, the app's internal,
  unscoped read, asked as someone signs into a client (authorize, a device's approval) and for every token issued, with
  the subject, the client, how the sign-in was proved and the external login's claims (`SignInAttempt`,
  `ExternalSignIn`). A refusal or another kind ends the session for good; a decision that can't answer is
  `temporarily_unavailable`. Checked at start: internal, unscoped, a read, never `[Cached]`.
- **Every person's, staff's and guest's token carries `sid`**, in its identity token too and told at introspection: the
  provider's sign-in, the same across refreshes, a device's approval its own. Signing out at once with a hint holds its
  `sid` to the browser's sign-in.
- **A guest's browser approves no device, and an approval holds the account as authorizing does** (its stamp, lockout).
- **A pending external login too large for its cookie is refused** on the page, rather than lost.

## Levee.Web
- **`User.LeveeCaller()` answers `Caller.Staff`**, and a refresh answered `temporarily_unavailable` keeps the session on
  the token it has, asked again at the next request.

## Levee.Analyzers
- **LEVEE044 holds a staff record's shape:** `(string Subject)`, none of `IMemberPrincipal`, `IScopedPrincipal`,
  `IParentScopedPrincipal` or `IAccessLimitedPrincipal`, its `Kind` `SubjectKind.Operator`; a person's, staff's or
  guest's record may take `string SessionId`, mapped from `sid`.

## Docs
- **[Staff, and who signs into which web](docs/sign-in.md#staff-and-who-signs-into-which-web)**, and the decisions it
  records.
