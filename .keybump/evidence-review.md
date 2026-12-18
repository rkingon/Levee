---
bump: patch
---

## Upgrading
- **An antiforgery data provider of the Host's registered after Levee's refuses the start:** it would replace the binding of
  the provider's forms to the sign-in they were rendered for. Register it above `AddLeveeHost(...)`, where Levee keeps its
  data beside the Host's own.
- **Under a policy evaluator of the Host's, an endpoint that authenticates by Levee's default maps no one**, as one whose
  policy names a Levee scheme already did, though the evaluator hands back the default's own result: leave policy
  evaluation to ASP.NET Core's.
- **A Host consent read by `Levee.Identity.Session` binds its form to that sign-in:** while 0.18.0 and 0.18.1 Hosts serve
  side by side, a consent form rendered by one and posted to the other is refused as expired and asks again.

## Levee.AspNetCore
- **A Levee scheme's answer is the one its own handler gave:** a result for one of Levee's schemes that another of them
  answered (an authentication service of the Host's asked for one, answering with another's) maps no one.
- **A user one of Levee's schemes answered, set where the endpoint's policy authenticated no one, maps no one**, never the
  anonymous caller.
- **A Levee refusal in an endpoint's policy stands** whatever policy the Host evaluates for the same endpoint after it.
- **A mapping reads the credential's properties as its scheme answered them** (its expiry, its token), as 0.18.0's did.

## Levee
- **A mapping supplies no sign-in of its own:** a record taking a `SessionId` holds only the one its credential names, none
  where it names none.

## Levee.Identity.Host
- **A Host consent's form is bound to the sign-in its session read**, as the provider's pages' are: one rendered before the
  same person signed in again is refused as expired.
