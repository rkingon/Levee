---
status: built
release: 0.17.0
from: the maintainer
---

# A holder carried wherever the scope goes: kept reads, keys, records, jobs and sealed credentials, each one holder's

[A holder below the scope](a-holder-below-the-scope.md) held a holder's rows by Postgres and left what's kept beside a
call to carry it later. Each now does, the way it carries the scope: a call holds none, one holder, or every holder
(`Holders.Any`), and that state goes into what's kept of it.

- **A `[Cached]` read** is kept under its holder and whether it reaches every holder, beside its scope, a shared read's
  too; a read whose nested read (sent, admitted or pulled) holds otherwise, or is refused for its holder, keeps nothing.
  #288's stopgap, a held call's read never kept, is gone.
- **An idempotency key** is claimed under `(scope, subject, operation, key, holder)`, the holder from the transaction,
  and replays only to a retry reaching the same holders. A child send's key hashes its parent's holder or reach. A held
  claim on a schema without the holder is refused, never answered across holders.
- **Records:** the audit (and its aggregates and parts), a billed send's record and a once marker carry `holder` and
  `every_holder`, filled from the transaction's own settings. The app's role reads them as it reads the call's rows: a
  restrictive policy, its own and the project's plain records, every holder's to an operation reaching them; the drain's
  role and the owner read every one. A once marker and a vendor's idempotency key are a holder's own, so one agent's landed
  effect never answers or suppresses another's; a held send's record is ended by its holder's call alone.
- **Jobs:** an operation's job carries its enqueuer's holder (`JobPrincipal`, now an `IHeldPrincipal`), a process the holder
  it was started in. The queue's guard holds the stamp's holder to the transaction (`levee.caller_holder` beside
  `levee.caller_scope`); a job is restored holding exactly its holder, none included, or it doesn't run; its target, a
  process's steps, a discard and a cancel are compared by holder as by scope, and by every-holder reach. A process isn't
  started from an operation reaching every holder: it's held to one.
- **Sealed purposes, manage ≠ use:** a `Sealed<T>`, a `TenantEndpoint`'s path and an OAuth grant's tokens on a held row
  are sealed under `holder:{h}` beside their slot. Only a call holding that holder opens one; a call reaching every holder
  lists, rotates (sealing under the row's holder) and disconnects, and opens none, a held row's or the project's. A long
  step's handover reads a held table (`ProveAsync(held: true)`) as its process's holder.
- **Product events:** each carries what its call held (`ProductEvent.Holder`), opaque as its scope: a committed one its
  audit record's. Null holding none, refused before a scope, reaching every holder, and on every record from before. Sent
  as it is, never `[personal]`: a surrogate the app keys by a row id, as the subject is.
- **Signals:** unchanged from #288, by decision: a held call's signal names no row.

**Why:** #288 held a holder's rows, and left everything kept beside a call keyed by its scope alone: a sibling agent sending
the same idempotency key got another's answer, a kept read couldn't be kept at all, a job ran holding none, and a credential
sealed on an agent's row opened for any call that could load it. Carrying the holder exactly where the scope already goes,
with an unheld call's keys and purposes byte for byte what they were, closes each without a second idea to learn: a holder
is one more part of "where", never a filter in a handler.

## Compatibility

- **Jobs queued before 0.17** have no holder and run holding none, as they did, restored as before. One whose restorer now
  hands back a held principal doesn't run (`HolderUnrestored`): it was authorized holding none. Its row is read as holding
  none and reaching no other holder's rows, whether or not it kept a target (where it didn't, its end's target is its
  partition, if it has one): one whose operation has since come to reach every holder (`Holders.Any`), or whose input now
  names a holder, is refused `scope.violation`, and only a caller holding none, or reaching every holder, cancels it.
- **Idempotency records** from before hold `''` and `every_holder = false`, so they replay to the caller holding none that
  made them; the primary key gains `holder` in place. Once markers likewise.
- **Credentials, endpoints and grants sealed before 0.17** keep their purposes wherever their row holds none, and open as
  before. A row given a holder through the unit of work has its `Sealed<T>` and endpoint sealed again under that holder in
  the same save; its grant is disconnected first and consented to again (`GrantHolderChanged`). A row given a holder in
  SQL keeps a ciphertext that no longer opens: taken in again, never carried.
- **Product events** from records written before 0.17 carry no holder, and a drain on a schema its owner hasn't upgraded
  yet reads none rather than stopping; a drain's process from before 0.17 reads none at all, so a drain carries them
  consistently once every process draining it is upgraded. A field the event adds as a result's member is added, so no reader is stranded.
- **An installation from 0.16** upgrades with every row kept: columns added with defaults, keys widened in place, and the
  queue's holder check in the grants (`levee_oxbow_holds`), so no jobs-guard rerun is needed.

## What downstream relies on

- **C2 (vendor consent):** seal the attempt and the PKCE verifier under the grant's `OAuthGrantKey` (its `Holder` is the
  row's, as Levee loaded it, null for none) through `OAuthGrants.Purposes`, and make the key with
  `AuthorizationCode.Key`, which refuses another holder's call and every holder's. Disconnect stays every holder's.
- **C3 (resource credentials):** a key issued to a holder makes its caller an `IHeldPrincipal` (itself an `IScopedPrincipal`;
  a blank scope is still refused as it runs) in its scope; everything
  above (cache, keys, records, jobs, opening) follows from `HeldBy(principal)`. Nothing else to carry.
- **D1 (inbound):** `InboundRootIsolation.ProveAsync(held: true)` proves a held table and returns its holder column
  (`RootIsolation.Holder`); `HeldOpen.Refusal` is the use check; `DeliveryBound`, job args, the cache key and process
  confinement carry a holder once the binding names one. Binding a vendor's delivery to a held root is D1's: it needs
  the receipt's namespace, its dedupe, poll cursors and socket claims to carry the holder, the root read discovering the
  holder before opening its keys as that holder, and the start proof and locking rereads with `held: true`. Until then a
  held root stays refused at start. Built: [a vendor's delivery bound to a held root](a-vendors-delivery-bound-to-a-held-root.md).

## Not taken

- **Opening a credential sealed holding none on a held row** (a fallback to the old purposes): a credential would follow
  its row from holder to holder. Sealing again as the row is taken, through the unit of work, is the one path that keeps it.
- **A refused call's holder from its credentials alone:** refused before it had a scope, its event names no scope, and a
  holder repeats from one scope to the next (`agent:1` in two projects), so it would name no one.
- **A holder on the OAuth ledger's row:** the tokens are already sealed under the row's holder, and the ledger's functions
  are Levee's alone (LEVEE004 now refuses the app's SQL calling `levee_oauth_*`, `levee_billed_send_*`).
- **Holder-aware change signals:** NOTIFY has no listener privilege and caps its payload at 8000 bytes, so a key only a
  holder may see can't travel on `levee_signals`; a held call's signal keeps saying only that something changed.
- **The holder in the queue's caller array** (`levee_oxbow_caller`): it lives in the jobs guard, which an upgrade doesn't
  rerun; the args' holder already partitions a unique job's key, and the grants check the stamp.
- **A process reaching every holder:** its steps would be held to no holder; each holder's work is a job of its own.
