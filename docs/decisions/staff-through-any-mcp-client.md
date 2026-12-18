---
status: open
release: next
from: the maintainer
---

# Staff through any MCP client

Open, arriving in 0.18.1: in 0.18.0 a Host composing `t.Staff()` or `.LeveeStaffAccess(...)` doesn't start, told to take it
out and keep staff on their own sign-in at the Host, where Levee's administration, the Approvals page and the Credentials
page are theirs. **Why held back:** 0.18.0's correctness reviews found the binding of a staff delegate's validated
credential to the authentication result Levee maps not yet sound across every Host customization (results a Host copies
or replaces, policies merging several schemes, a pipeline that reads another scheme's answer meanwhile), and the holds
an approval's spend takes not yet held through every write they authorize; the connector continues on
`staff-connector/0.18.1`, with [the Host's authentication pipeline trusted](the-hosts-authentication-pipeline-is-trusted.md)
as its boundary. The design below is what 0.18.1 ships.

The design: the platform's staff connect any third-party client a member could
(`o.ThirdPartyClients(t => t.Staff(...))`), for the words a resource offers staff (`.LeveeStaffAccess(words)` beside its
mark), as a staff delegate: `Caller.StaffDelegate`,
the app's `[SignedIn(Caller.StaffDelegate)] (string Subject, string Client, IReadOnlySet<string> Access)` record, an
`IStaffDelegatePrincipal` with no membership and no scope, recorded as an operator. The app's decision admits it as
`SignInAs.Staff`, and only under the platform's grant (`o.Staff()`): staff from a table of the app's own connect nothing.

- **A sign-in of its own:** whatever the client asks (no `prompt=login`, no `max_age`), the connection goes on only for a
  sign-in on the provider's pages made for that very request, by that browser's sign-in session, its account's second
  factor included; the proof covers the client's parameters alone, never the consent's answer or what the provider adds.
- **Words selected, never defaulted to a write:** the consent page offers the words the client asked for of the staff
  words, each a checkbox, a word any write declares never selected; asked none, the reads alone. Selection is read only
  from the answer, the offer and the grant from the kept request, answered once.
- **Lifetime the app's:** `s.Duration` (an hour) and, off by default, `s.Refreshes(lasting)`, both counted from the
  sign-in, never moved by a refresh, and bound to the connection as it's granted (its deadline, each token's duration and
  whether it refreshes), so the app shortening or turning them off ends what outlives the new terms and lengthening them
  extends nothing issued.
  Validated as set: a Duration of a minute to a day, a lasting of the Duration to 90 days.
- **Held on every use:** the Host's validation, a stream's recheck and the code's and refresh token's redemption each
  hold the token to the grant it was issued under (revoked, it ends it, whichever grant matches the staff since) and its
  connection (revoked on Connected apps, or replaced), and an access token to the duration the connection holds now; the
  app's decision is asked again at every redemption; introspection tells no other server of it.
  The generated mapping makes the record of the credential the Host's validation kept with the request, before the Host's
  claims transformation, for the very result a Levee entry point maps, and binds it to that connection (consent, grant,
  resource, client), which the framework reads and the app's record never carries; claims alone make neither a staff
  delegate nor staff. A record bound to none is a staff delegate still, and queues nothing either.
  **Why the token names its credential:** a result carries the token it was validated from (its properties keep it)
  through a transformation and a clone, where its principal object doesn't; a user set in its place carries nothing, and
  a request's credentials are that request's alone while it runs. A policy merging several schemes' results is read of
  each scheme's own answer (a forwarding scheme followed), never asked again of the authentication service, which a Host
  may decorate. Tied to the principal object instead, a clone loses it and a user set since can take it; tied to the
  scheme a ticket names, a forwarding scheme loses it.
- **Attribution:** the audit names the staff member, as an operator, and the client; a read is observed with the client,
  the operation span's `levee.client`, where the audit keeps writes alone.
- **Queued work:** none. A staff delegate's enqueue or process start is refused (`staff.connection_queued`), and so is
  the call that asked, its write rolled back, whatever its handler (or a handler whose send it was) makes of the refusal. Queued work runs later, in a worker, where the consent (the identity provider's) can't be read, and would
  need its grant, its deadline and its consent carried through job ends, discards and settlement; nothing of the
  connection's authority survives an enqueue, so nothing old workers could pick up exists. What Levee's own modules queue
  as the platform (an invitation's email) runs as the platform, whatever becomes of the connection; an admin retry or
  replay keeps the work's original enqueuer.

- **A destructive call (`Destructive = true`) approved by a person:** Levee.Identity's approval keeps the refused call for
  the staff member who asked (through which client and connection), shows it on the provider's Approvals page to them
  alone, freshly signed in under a live grant, and spends it once by that very call in the call's own transaction
  ([a destructive call staff approve](../sign-in.md#a-destructive-call-staff-approve)).

- **A credential asked for is taken by the person:** a client's `levee.keys.issue` / `levee.clients.issue` answers a
  receipt; the staff member takes the secret on the provider's Credentials page, freshly signed in under a live grant,
  while the connection that asked still stands ([a credential staff take](../sign-in.md#a-credential-staff-take)).

**Why:** staff reach the platform's own operations, so a client acting for them is the most a prompt injection could
steer: hence a fresh sign-in the server enforces, words a person selects with writes never defaulted, a short default life
with refresh the app's choice, and the grant and connection read on every use. Any client is eligible because staff, like
members, use the clients they use; the consent page says who runs it hasn't been verified.

**Rolling it out:** every Host that validates or introspects tokens, and every queue worker, runs this release before any
Host takes staff's connections.
