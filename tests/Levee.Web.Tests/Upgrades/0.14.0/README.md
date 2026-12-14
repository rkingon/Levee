# Sessions as 0.14.0 wrote them

Minted by the tagged `v0.14.0` code, its own `Levee.Web.Tests` harness (`AddLeveeSignIn`, its cookie handler and its
`KeepAsync` refresh), at the harness's clock, 2026-12-06T12:00:00Z, under `SetApplicationName("Levee.Web.Tests.SignIn")`
with the key ring in `keys/` (a test's own, nothing else's):

- `signed-in.txt`: a person's session (`sub` ada, `levee_caller` person, no `sid`: a provider that omits it).
- `twin.txt`: another sign-in of the same person at the same instant, its own tokens; `twin-claim.txt` the same with a
  claim of its own (`auth_time`).
- `independent.txt`: another sign-in of the same person a second later.
- `renewed.txt`: `signed-in.txt` as 0.14.0 renewed it six minutes on, its refresh answered with a rotated token.

`whole/` keeps each ticket whole in its cookie, with no claim naming its sign-in; `jti/` the same, each sign-in carrying
its identity token's `jti`; `stored/` in the app's `ITicketStore`, its entries (`tickets.json`, each key's
`TicketSerializer` bytes, as the store held them after the renewal) beside the cookies that name them.
