---
status: built
release: next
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

Upgrading: a cursor kept before 0.22 has no binding. One under a grant is read from nothing at its first claim; one with no
grant is adopted. Through the rolling deploy a 0.21 Worker never claims a cursor a 0.22 one bound to a grant, and its
fan-out sweeps only cursors none bound.

**Why:** a held seat's mailbox that briefly left its source's filter (connected, then reconnecting) lost its cursor and
started from nothing on return; worse, with the Worker down across a disconnect and a reconnect the sweep never ran, and the
old consent's cursor was read against the new consent's mailbox, possibly another account's. Binding the cursor to what it
was read under, checked as it's claimed and as its page is kept, holds whatever ran or didn't; sweeping by what it's bound
to rather than by the filter keeps what the filter only paused.

Not taken: binding to the generation that stands at the first read after the upgrade (no Worker can tell a reconnect that
happened while none ran); the inbox's dedupe identity made consent-aware (a poll and a webhook of one connection share it on
purpose, and every kept key would change meaning: an account whose vendor's ids repeat across accounts names its events by
the account too); a held socket's claim, bound the same way, [open](a-held-socket-bound-to-its-consent.md).
