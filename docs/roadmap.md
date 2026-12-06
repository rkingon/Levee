# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in the changelog and the decisions.

## 0.9.0

What every app still writes by hand. Each item ships in a 0.9.x patch release of its own, once it's built.

### Pipeline

- **A quota declared on its operation.** Lookups per hour, sign-ups per address, invitations per day: every app limits
  something, and what it writes compiles wrong, a count then an insert that two calls pass at once, or a quota reserved
  in an admission, which decides and doesn't act (LEVEE117). An operation declares its quota (a name, what it counts by:
  the subject or the scope, a limit and a window), and the unit of work reserves it atomically with the write, refusing
  past it with a code every client reads. Whether an unreachable count lets a call through is the app's, declared.
- **A recompute held to the inputs it read.** [A value derived from an aggregate](derived.md) is right for the inputs
  it was computed from, not for every write of its root: a root's version moves on a change the value never read, and
  every app writes the same loop (refused `store.stale`, read again, compare its inputs, publish again). The derived
  value names the root's members it depends on, Levee keeps their fingerprint, and a recompute is stale only when they
  moved. The root keeps one version; [the decision against a second one](decisions/a-write-held-to-a-root-it-only-reads.md)
  stands.

### Sign-in, what's left

What 0.8.0's sign-in left to the app.

- **An external login linked to an account that exists.** A login signs into the account it was linked to, or makes
  one of its own: an address a provider names is never matched, since only a code confirms one, so a person who signed
  up by code and then by a provider has two accounts. Linking it to the existing one once that account's owner proves
  control of it, by signing into it (a passkey, a code to its confirmed address) as the login is added.
- **An abandoned registration removed.** A password's registration that started confirming its address by a code and
  never finished stays in the store, matching nothing; removed after a lifetime, as an unused guest is. An account with
  no confirmed address by design (a passkey's, an external login's, a password's with no code declared) is kept.
- **A guest beyond one browser.** A guest is held by one browser's cookie alone, removed after 30 days unused
  (`GuestLifetime`): another device, or a cleared cookie, loses what it made. A way back to the same guest, short of
  verifying.
- **A founding that sees everything written.** A partition is `scope.taken` once a member or an audited write names it;
  a platform's write whose audit names no scope, a write from before an installation kept per-partition counts, and a
  vendor send a failed founding made aren't seen. The check takes them too, so the documented exceptions go.
- **An invitation's email whatever becomes of its inviter.** It's enqueued as whoever invited, so its delivery depends on
  the app restoring that inviter (`IJobPrincipals`) and its policy granting them the send. Sent as the platform, the
  inviter named in its input.

### Postgres

- **A table only the platform reaches.** Secrets, staff and their reasons, a phone's challenge before anyone exists,
  unpublished administration: every app has tables no tenant may read, and `Shared` reads `using (true)`. An app writes
  its own forced policy, which Levee's start check can't vouch for. `EnablePlatformOnly(table)` holds it to platform
  operations alone, read and write, and the start check takes it as it takes the others.

### Vendors

- **An action with no idempotency key.** An SMS, an enrollment, a vendor that never took a key: such an action can't be
  declared, since each kind Levee has would be untrue ([its decision](decisions/vendor-without-a-header-idempotency-key.md)).
  `Acts.Once` sends it once, a marker recorded before the send, and names a read that answers whether it landed, which
  Levee runs before any send again after a lost answer.
- **A paid public read kept for everyone.** A market rate, a search: an unscoped read that bills a vendor answers every
  tenant the same, and every app persists it by hand. `[Cached]` keeps it across scopes, and the billed send it saved is
  in the record, so the cost it didn't pay shows.
- **An answer read only so far.** Every provider's answer is read from its stream up to a cap, set per registration,
  where it's read whole today; past it, the send is `provider.unexpected_response`. An unbounded read is a bug against
  any vendor, trusted or not.
- **A vendor polled into the inbox.** A webhook is missed (a vendor's outage, an endpoint it disabled), and some vendors
  have none, so every app polls as a backstop or as its only way in, its cursor, overlap and one reader per connection
  hand-rolled. A source's connections polled into the same inbox under the same event keys, one reader per connection,
  the cursor Levee's ([its decision](decisions/a-vendor-polled-into-the-inbox.md)).
- **An adapter whose actions act, scaffolded.** `generate adapter` writes reads alone today; a keyed or idempotent action
  too, its test run as an External operation's by `AdapterOperation.Enter()`
  ([its decision](decisions/scaffolding-adapters-whose-actions-act.md)).

### A tenant's endpoint

Outbound to a destination the tenant controls, the mirror of [inbound from a connection](inbound.md#from-a-connection):
the app's contract served at a tenant's URL, or an action the app lets a tenant bring. Which capabilities a tenant may
point elsewhere, the action and envelope a custom one is sent as, and what's done with an endpoint that keeps failing
are the app's; Levee holds where the call may go and what it carries.

- **The endpoint, a value on the connection.** A provider's origin is fixed where it's registered
  (`SealedSentOffItsOrigin`); a tenant's is a value on the app's connection aggregate, as `Sealed<T>` is, never a string
  a handler passes, so a handler sends only where the connection it loaded points. Checked as it's saved, by its syntax
  alone: https, no user info or fragment, an IP literal in a blocked range refused, no DNS. Its origin is kept in the
  clear; its path and query may be sealed, since a catch-hook's URL is itself a credential. Records, logs and spans name
  the origin, never the path.
- **The credential held to the endpoint.** A sealed credential on the connection is bound to the endpoint's origin as
  it's sealed, in its associated data beside the row it's bound to: a changed URL, by the app or by hand in the
  database, leaves the credential unopenable until the tenant supplies it again, so whoever can edit the endpoint can't
  send its secret to their own host.
- **No private destination.** Each connection's resolved address is checked as it connects, so DNS rebinding can't
  pass it: loopback, private, link-local, CGNAT (`100.64/10`), `240/4`, multicast, unspecified, the cloud metadata
  addresses (`169.254.169.254`, `fd00:ec2::254`), unique-local (`fc00::/7`), and IPv6 forms of IPv4 (mapped,
  `64:ff9b::/96`, `2002::/16`) refused. Redirects stay refused, as for every provider. A proxy is refused for a tenant's
  registration, since it would connect for it. Localhost only in Development, refused at start anywhere else, Testing
  included; `Levee.Testing` gives a resolver seam beside the fake vendor wire.
- **A send signed by the tenant's secret.** `ProviderCredential.Signed(sealed, ...)`: Standard Webhooks
  (`webhook-id`, `webhook-timestamp`, `webhook-signature`), the outbound twin of `InboundSignatures.StandardWebhooks`,
  computed at the last handler for each attempt, so the secret never opens in the app's code. Every live slot of a
  rotation signs, as inbound verifies two. A write's `webhook-id` is its `Acts.ByKey` key, which the app makes where it
  decides to send, stable across retries and reruns; a read's is minted by the credential, never a key. Deduplicating on
  it is the tenant's to do, which the app's published contract says.

### Jobs

- **A process that gives up, recorded.** A job's end is recorded once, with its discard
  ([its decision](decisions/a-jobs-end-recorded-once-with-its-discard.md)); a process's isn't, so an app guesses from a
  deadline of its own and writes a reconciler. `IDiscardedAs<TDiscard>` on a process, sent once as it ends unfinished.

### Product events

- **A request host's observations drained.** A Host that serves requests and works no queue
  (`AddLeveeOxbow(jobs: null)`) still observes reads, refusals and a stream's opening; they reach the drains on the
  drain's role, not the jobs role, so a worker of its own costs no coverage.
- **A member's unit in the catalog.** Dollars, months, a rate: a warehouse reads a value by its unit, and a description
  isn't data. A declared event's member carries its unit, published with the catalog and held by `levee diff` as its
  type is.
- **A drain into object storage:** [its decision](decisions/an-s3-drain.md), decided.

### Gaps the audits and trials found

Correctness and safety gaps that wait for no consumer to trip on them.

- **A delivery's caller through its hook and its streams.** A send the inbound hook makes itself, and each item of a
  stream a delivery's handler opens, held to the delivery's binding as its handlers' sends are
  ([its decision](decisions/a-deliverys-caller-through-its-hook-and-its-streams.md)).
- **A flush from a change-detection callback refused.** The save marked running from its entry
  ([its decision](decisions/flush-from-a-change-detection-callback.md)).
- **Writes past the unit of work held to the version.** Three guarantees, each its own: an `ExecuteUpdate` of a root's
  table compared with the caller's `ExpectedVersion` ([set-based writes](decisions/set-based-writes-held-to-a-version.md));
  a raw write of a child's row moving its root's version ([raw SQL against a child
  table](decisions/raw-sql-against-a-child-table.md)); and a versioned operation held to one aggregate by the database,
  whatever writes it, an unversioned one still free to change several
  ([one aggregate per transaction](decisions/one-aggregate-per-transaction-in-the-database.md)).
- **History with EF's savepoints off.** Refused at start, or read another way, so no update goes unnamed
  ([its decision](decisions/history-without-automatic-savepoints.md)).
- **Nullability inside a result's collections.** Held on the wire at every depth, as an upgrade of its own, `levee diff`
  naming it ([its decision](decisions/nullability-inside-result-collections.md)).
- **A retired name in what a process keeps.** A process's input and its steps' results published beside the operations,
  so `diff` and `check` compare a retirement there ([its decision](decisions/retired-names-in-what-a-process-keeps.md)).
- **A retried write's self-committing child.** An operation a retried write sent that committed on its own isn't run
  again with the retry, each intended child kept the same across retries ([its decision](decisions/retried-write-with-a-self-committing-child.md)).
- **An interrupted External run.** A pending marker recorded before an effect outside `Levee.Http` acts, so the next run
  knows it may have happened, beside `Acts.Once`
  ([its decision](decisions/interrupted-run-of-an-external-operation.md)).
- **A `Conflicts` create that can succeed twice, refused.** Keyed by `context.NewId()` with no unique natural key to
  refuse the repeat, a repeat makes a second row ([its decision](decisions/conflicts-on-a-create-whose-id-levee-picks.md)).
- **A vendor key made where it's sent, refused.** A send id is the operation's that decides to send, carried to the
  adapter, never built in the handler that calls the port ([its decision](decisions/key-made-where-its-sent.md)).
- **A link's token checked by its handler, refused.** A Host route sending an operation with a `[Secret]` in its input as
  a principal it makes there, unless the operation is marked as the one that signs in
  ([its decision](decisions/link-route-in-the-host.md)).
