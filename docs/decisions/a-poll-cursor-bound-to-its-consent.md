---
status: built
release: 0.22.0
from: a consumer
supersedes: a-vendor-polled-into-the-inbox
---

# A poll's cursor bound to its consent, kept when its root leaves the filter

Built: a polled cursor of a root with an OAuth grant, and each of its children's, is bound to the grant on the row and to the
generation each provider's consent stood at as it was claimed. A cursor taken under one consent is never read or advanced
under another, whatever the Worker saw: a disconnect, a reconnect, a pending consent confirmed, the grant replaced or the
row retired moves what the root is bound to, and the next claim reads from nothing. The claim is taken with the root held as
the poll found it; the poll's read is held to the claimed consent (a send under the row's grant answers
`provider.consent_superseded` under another, nothing sent, and nothing it reads is answered from or kept in a read's cache);
a page read as the consent changed is kept nowhere, and a refusal under a superseded consent backs nothing off. A page's
moment is its accept's check: its read was fenced to the claimed consent, so one that commits after the check finds the
cursor bound to the consent before, which its next claim forgets. A root
`where` leaves out keeps its cursor, and resumes from it when it returns under the same consent: a cursor is swept only when
its row is gone or moved to another owner or holder, its consent superseded, or (a child's) its child no longer listed under
a root `where` takes. A root with no grant is bound to its row alone, as before. A consent held as none (a send fenced at
generation 0) is answered `provider.consent_required` while none stands, and `provider.consent_superseded` once one does.
A page read as its root stopped being the one read (out of `where`, moved) releases its claim too, so the next poll is
never answered held until the lease ends.

Built, from a trial: a consent the app confirms as continuing the one it replaces
(`AuthorizationCode<T>.ConfirmContinuingAsync(pending, replaced)`, the app's assertion after its read of who consented
that the same account was reached) carries the cursors bound to the replaced consent over to the new one, atomically with
the confirm: the grant keeps the generation the consent's line began at, written by that confirm alone, and a cursor whose
consent lies in the line standing is claimed under the new consent and read on from where it was. Only the consent
standing as the callback took its turn is continued; one disconnected, retired or never consented to answers
`provider.consent_discontinued`, nothing changed and the pending consent still waiting
([A consent the app confirms](../connections.md#a-consent-the-app-confirms)). A page read while the consent was continued
is kept nowhere, its claim released, and read again from the cursor under the new consent.

Upgrading: a cursor kept before 0.22 has no binding. One under a grant is read from nothing at its first claim; one with no
grant is adopted. Through the rolling deploy a 0.21 Worker never claims a cursor a 0.22 one bound to a grant, and its
fan-out sweeps only cursors none bound.

**Why:** a held seat's mailbox that briefly left its source's filter (connected, then reconnecting) lost its cursor and
started from nothing on return; worse, with the Worker down across a disconnect and a reconnect the sweep never ran, and the
old consent's cursor was read against the new consent's mailbox, possibly another account's. Binding the cursor to what it
was read under, checked as it's claimed and as its page is kept, holds whatever ran or didn't; sweeping by what it's bound
to rather than by the filter keeps what the filter only paused.

A reconnect of the same account read its feed again from nothing: for a mailbox's history after weeks, the vendor's own
cursor had expired, so the app fetched the whole mailbox again since the binding began. Levee can't tell an account, so
the app says so, and the safe default stays the one taken when it doesn't.

Not taken: carrying a cursor from any consent but the one standing (a consent before a disconnect, or one confirmed
without the declaration, is of another line, whatever account the app reads later); Levee reading the account itself (a
vendor's identity read is the app's action, `ReadsWhoConsented`); a page read during the continuation kept (its read was
fenced to the consent before; reading it again costs a page, keeping it would make the fence's answer depend on timing);
binding to the generation that stands at the first read after the upgrade (no Worker can tell a reconnect that
happened while none ran); the inbox's dedupe identity made consent-aware (a poll and a webhook of one connection share it on
purpose, and every kept key would change meaning: an account whose vendor's ids repeat across accounts names its events by
the account too); a held socket's claim, bound the same way, [open](a-held-socket-bound-to-its-consent.md).
