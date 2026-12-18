---
status: built
release: 0.18.1
from: an audit
---

# Is the Host's own authentication pipeline something Levee defends against?

From 0.18.1, yes for every decision Levee makes about who a request is; 0.18.0 trusted that pipeline whole. Its
`IClaimsTransformation`s, an `IAuthenticationService` it decorates or replaces, a cookie validation event of its own, and
the results it copies, builds or puts in the request's place are still the app's code, and Levee reads none of them
([every decision reads what Levee's own schemes answered](levee-reads-what-its-own-schemes-answered.md)).

**Defended**, whatever that pipeline does:

- **The caller an entry point maps** (`/ops`, `MapLeveeApi`, a stream, MCP and its resource gate) is the credential its
  endpoint's own authentication evaluated, the default authentication or ASP.NET Core's evaluation of the endpoint's
  policy, as Levee's scheme answered it for that request, its mapping held to that credential's subject and limits.
  Mapped as no one (refused, never the anonymous caller): another scheme's answer, or a user one of Levee's schemes
  answered, put in the place of what the endpoint evaluated; a result copied, renamed or built from Levee's; a policy
  merging Levee's credential with another success, or evaluated by an evaluator other than ASP.NET Core's. Another
  request's credential is never this one's: where the Host's authentication service answers one request with another in
  flight's, the request maps no one, or its own credential where its own call answered it. A Levee
  refusal in any evaluation of the endpoint's run refuses it. A Host's consent reads the session the one scheme its route
  names answered, whatever a policy merges beside it, its form bound to that sign-in.
- **A delegate's words** are those it was validated with; a code or refresh token is redeemed for the words its stored
  consent keeps at most.
- **The provider's own actions** (authorizing a client, approving a device, a consent, Connected apps, account changes,
  the staff pages) act for the account the browser's cookie names, its ticket copied as the cookie's handler read it,
  whatever Identity's stamp check or a validation event of the Host's, in Levee's place or around it, makes of it; their
  forms are bound to that sign-in. An external callback reads the provider's ticket the same way, and a sign-out the
  `id_token_hint` as the provider accepted it.
- **The staff pages' sign-in** (Approvals, Credentials): checked by the pages themselves from that ticket, whatever the
  cookie's validation event: fresh, not ended, its security stamp still the account's, the account able to sign in.
- **Staff:** claims alone never make staff, nor a staff delegate.
- **What Levee can't see:** an authentication service or policy evaluator registered after Levee's refuses the Host's
  start, and where Levee.Identity is composed, an antiforgery data provider.

**Assumed**, and the app's to hold:

- **The Host's own authentication code:** an authentication service it registers before Levee's, and the
  authentications and policy evaluations its own code makes (`AuthenticateAsync`, `IPolicyEvaluator`, an authorization
  result handler) with the user or result it then sets, swaps or merges, are the app's code inside the pipeline. Levee
  observes them but can't tell what they meant. They can choose among the genuine credentials Levee's schemes validated
  for the request (answer a call for one of Levee's schemes with another's, decide which evaluation's answer the request
  holds), but never make one: the caller is always a credential one of Levee's schemes validated, held to its subject and
  limits; forged claims never reach a mapping; a Levee refusal in any evaluation of the endpoint's run still refuses; and
  another request's credential is never this one's. Neither is refused at start, since that is where legitimate decorators
  and middleware are.
- **A scheme of the app's own** is the app's authentication: its answers map as their claims, never as staff, and what
  a hand-written mapping makes of them is the app's.
- **The cookie's own configuration:** its data protection keys, data format and session store; what they read back is
  what the browser presented. So is what the Host writes into it: a ticket its validation event renews, or one its store
  hands back changed, is what the next request presents.
- **The cookie's validation:** Levee's `OnValidatePrincipal` refuses a sign-in that ended, a guest moved or swept, and a
  stale security stamp. A Host that replaces it takes those checks over: Levee still acts only for the account the
  cookie names, but outside the staff pages may serve a sign-in Levee's would have refused.
- **Passkey ceremony state:** Identity keeps a ceremony's operation, challenge, browser and lifetime in its two-factor
  cookie and reads it through the Host's authentication service; Levee trusts that state's integrity. It holds the
  account a ceremony acts for: a passkey is added only to the account the browser's cookie presented, a sign-in is the
  account the stored passkey proves, and the sign-in a ceremony offers is the presented one.
- **Levee.Web's session evidence**, a stated boundary: the web process's own pipeline (its handlers, transformation,
  decorators and the generated `ForwardCredentials`) chooses which of its sessions' tokens a call carries and how the web
  presents them to the same browser. It grants nothing the Host doesn't validate again: every platform call's token is
  validated and mapped by the Host as above, and a guest merge by the Host validating both tokens. The Host can't tell
  which browser a token was sent for.

**A stated limit**, failing closed: on an endpoint that allows anonymous callers, an `IAuthorizationPolicyProvider` that
answers the endpoint's policy differently when it's asked again in the same request (a non-caching provider whose answer
changes) can make a valid Levee credential map no one, since authorization decides on no evaluation there and Levee can't
read the policy again as it ran. Nothing is granted that wasn't; the caller is answered 401.

**Why:** 0.18.0 trusted the pipeline because Levee's reads came after it; five reviews each found a decision reading a
principal that pipeline had passed through, or pairing facts from two reads. Reading every decision from what Levee's
own scheme answered for that request ends that, and what stays assumed is what Levee doesn't produce: the app's own
schemes, the choice its own authentication code makes among genuine credentials, the cookie's configuration,
Identity's ceremony state and the web's own sessions
([What Levee defends against](../security.md#what-levee-defends-against)).
