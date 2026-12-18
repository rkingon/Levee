---
bump: patch
---

## Upgrading
- **Beside Levee.Identity, an antiforgery data provider of the Host's registered after Levee's refuses the start:** it
  would replace the binding of the provider's forms to the sign-in they were rendered for. Register it above
  `AddLeveeHost(...)`, where Levee keeps its data beside the Host's own.
- **Under a policy evaluator of the Host's, an endpoint whose policy names no scheme maps no one where the default is
  Levee's or one of Levee's schemes answered or refused a call the evaluator itself made**, as one whose policy names a Levee scheme already did,
  though the evaluator hands back the default's own result: leave policy evaluation to ASP.NET Core's.
- **A credential Levee's scheme refused in any policy evaluation of an endpoint's run refuses the request**, an evaluation
  the Host makes for its own ends (in middleware, an authorization result handler) included, though the endpoint's own
  policy names only the app's scheme, and one naming no scheme the Host evaluates makes the default's refusal count: a
  request presenting a token it means to be read by the app's scheme alone sends it where no Levee scheme is evaluated.
- **A Host consent read by `Levee.Identity.Session` binds its form to that sign-in:** while 0.18.0 and 0.18.1 Hosts serve
  side by side, a consent form rendered by one and posted to the other is refused as expired and asks again.

## Levee.AspNetCore
- **A Levee scheme's answer is the one its own handler gave:** a result for one of Levee's schemes that another of them
  answered (an authentication service of the Host's asked for one, answering directly with another's) maps no one.
- **A user one of Levee's schemes answered, or a result bearing anything of Levee's, set where the endpoint's policy
  authenticated no one, maps no one**, never the anonymous caller; a call for the default as it was, answered with another
  scheme's answer, is no app's own.
- **A Levee refusal in any evaluation of an endpoint's run refuses it**, whatever the Host evaluates around the endpoint's
  own (middleware's, an authorization result handler's, on an endpoint allowing anyone), one naming no scheme handing on
  the default's refusal; otherwise the endpoint maps the evaluation of its own policy as authorization combines it, never
  one the Host makes of another, and a run an error handler or a status page makes is selected of its own alone.
- **A mapping reads the credential's properties as its scheme answered them** (its expiry, its token, OpenIddict's token
  principal), as 0.18.0's did.

## Levee
- **A mapping supplies no sign-in of its own:** a record taking a `string SessionId` holds only the one its credential
  names, and is made only of a credential naming one, as the generated mapping makes it; one whose `SessionId` is optional
  holds none where the credential names none.

## Levee.Identity.Host
- **A Host consent's form is bound to the sign-in its session read**, as the provider's pages' are, a token the Host mints
  before the route runs included: one rendered before the same person signed in again is refused as expired.

## Docs
- **The Host's own authentication code is assumed, not defended**
  ([the decision](docs/decisions/the-hosts-authentication-pipeline-is-trusted.md)): an authentication service it registers
  before Levee's, and the authentications and policy evaluations its own code makes with the user or result it then sets,
  can choose among the genuine credentials Levee's schemes validated for a request but never make one, so forged claims
  never reach a mapping; neither is refused at start, where legitimate decorators and middleware are.
