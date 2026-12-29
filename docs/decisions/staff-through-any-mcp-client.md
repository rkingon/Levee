---
status: built
release: 0.18.1
from: the maintainer
---

# Staff through any MCP client

Partly superseded by [a staff reconnection starting from what was granted last time](a-staff-reconnection-starts-from-its-last-choices.md):
since 0.29.0 a reconnection of the same client starts from what was granted last time. A first connection still never has a
write selected for its staff member.

Built in 0.18.1 (0.18.0 refused it, `t.Staff()` at the build (LEVEE180) and `.LeveeStaffAccess(...)` at the Host's
start, while its reviews found the binding of a staff delegate's validated credential, and the holds its writes take, not
yet sound; 0.18.1 binds every Levee decision to what its own schemes answered and holds a connection's standing where its
calls run). The platform's staff connect any third-party client a
member could (`o.ThirdPartyClients(t => t.Staff(...))`), for
the words a resource offers staff (`.LeveeStaffAccess(words)` beside its mark), as a staff delegate: `Caller.StaffDelegate`,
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
  The generated mapping makes the record of the credential the endpoint's own authentication used, as Levee's scheme
  answered it before the Host's claims transformation, and binds it to that connection (consent, grant, resource, client),
  which the framework reads and the app's record never carries; claims alone make neither a staff delegate nor staff, and
  a result Levee didn't see answered is no one ([every decision reads what Levee's own schemes answered](levee-reads-what-its-own-schemes-answered.md)).
  A record bound to none is a staff delegate still, and queues nothing either.
  **What spends under it holds it:** a connection's standing is a row in the app's database (its consent's terms as
  granted), kept as the consent is made; an approval's spend or keeping and a credential's issue or redemption hold that
  row and its grant for share in their own transaction, reading the connection's deadline after their last wait, and every
  revocation Levee makes of the consent ends the row first: a revocation commits before such a write reads it or after
  it, and every wait between them is one Postgres sees ([a destructive call staff approve](../sign-in.md#a-destructive-call-staff-approve)).
- **Its writes hold it:** every write through a connection holds its standing row and grant from before its admissions to
  its commit, its deadline read again as its handler starts, so a revocation commits before the write reads them (refused,
  nothing written) or after it.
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

**Rolling it out:** every Host that validates, introspects or revokes tokens or consents, and every queue worker, runs
0.18.1 before any Host takes staff's connections: an earlier Host neither holds a staff delegate's token to its connection
nor ends a connection's standing as it revokes its consent (0.18.0 refuses a staff delegate's token where it takes no
staff connections, and revokes a consent's authorization alone).
