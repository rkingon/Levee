---
status: built
release: 0.12.0
from: a consumer
---

# A person's session ended everywhere

Built: a provider sign-in (`sid`) ends for every client it reached when a web revokes its refresh token or its person
signs out at `connect/endsession` (at once for the web naming it, or confirmed on the sign-out page); every token
carrying it is then refused as it's used (a request, a stream's recheck, introspection, a refresh or a code), as a
registered client's is, and its cookie signs no one in. `SignInAttempt.Session` is the `sid` the decision's tokens carry.
`o.SignIn.SignsOut(ended => ...)` names the app's operation, sent once per confirmed sign-out, retried by the provider's
sweep within the dispatcher's replay window (an `IdempotencyKeyLifetime` under 20 minutes, which leaves no sweep
inside it, refuses the start). One rule (`TokenHolds`) holds every token to its guest, its registered
client, its sign-in and its staff grant, wherever it's used. Ended sign-ins are kept, not swept.

It holds from when the provider and every Host run 0.12.0: a revocation or sign-out a 0.11.0 provider handles during a
rolling deploy records no ended `sid`, then or later, and a 0.11.0 Host or provider reads none. No start check holds it:
a 0.12.0 Host can't see which release the others run, so the upgrade's order is the operator's.

**Why:** revoking a web's refresh token ended that client's session alone: the other webs one sign-in reached, and the
access tokens of all of them, lived on. Holding each token to its sign-in where it's used, by one rule beside the others
it's held to, means no handler overwrites another's recheck, and a stream, introspection and a refresh agree. What bounds
every credential that could carry an ended `sid` isn't recorded, so a row is kept rather than swept on a guess.

What would bound a sweep: a row can go once nothing issued before `ended_at` could still be presented carrying its `sid`,
which is `ended_at` plus the longest lifetime any such credential was issued with: a refresh token's
(`RefreshTokenLifetime`), an access token's (`AccessTokenLifetime`), a code's, and the sign-in cookie's (a guest's
`GuestLifetime`, or the app's own cookie lifetime, sliding where it slides). Each is a setting an app changes between
deploys, and the one a credential was issued under isn't kept with it, so today's setting can't prove yesterday's
token gone. A sweep needs each credential's expiry recorded against its `sid` as it's issued (the latest per `sid`), then
removes a row past it. Until then a row is a `sid`, a subject and its instants: one per ended sign-in, not per request.
