---
status: built
release: 0.18.0
from: an audit
---

# Is the Host's own authentication pipeline something Levee defends against?

No: in 0.18.0 the Host's authentication pipeline is a trusted boundary. Its `IClaimsTransformation`s, an
`IAuthenticationService` it decorates or replaces, and the authentication results it copies or replaces are the app's
own code, as its handlers are. What Levee holds whatever that pipeline does: a token's validated words cap what a
delegate does; a code or refresh token is redeemed for the words its stored consent keeps at most; the provider's own
actions (authorizing a client, approving a device, Connected apps, the staff pages) act for the account the cookie
presented, read before any transformation; and claims alone never make staff. What it doesn't: a transformation or
decorator that substitutes another account, or misreports a scheme's result, on the session a consent's route reads
(`MapLeveeConsent`'s Host side), on the provider key an external sign-in's callback reads, on the `id_token_hint` a
sign-out reads, or that pairs one cookie's account with another ticket's freshness. 0.18.1 hardens those four, each read
from evidence taken before the transformation, together with
[staff through any MCP client](staff-through-any-mcp-client.md).

**Why:** that pipeline is app-authored code that could already make any principal it likes, so a Host substituting an
account there has chosen to; Levee holds what a third party's token or a person's browser presents, and states where its
reach ends rather than claim more ([What Levee defends against](../security.md#what-levee-defends-against)).
