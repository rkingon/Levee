---
status: built
release: 0.0.1-alpha.5.1
from: a trial
---

# A send the vendor bills for (`Billed = true`)

Declared on the action, by what it does and that it's billed, and recorded by Levee.Http: before anything leaves, the
send's record (provider, action, operation, subject, scope, a send id) commits in a unit of work of its own, opened under
the operation's scope and principal; after it, its outcome (answered with a status, or failed, and whether it may have
reached the vendor). The app reads them back through `IBilledSends`, held to its scope. The send id goes to the vendor in
the action's `SendIdHeader`, where it names one. Levee sends a billed action again within the call only after an attempt
that failed before the wire; one handed to the wire is answered, transient, for its caller to decide. `Billed` goes on
any kind, `ByKey` included. No rule. The ledger keeps one row per logical call, its attempts before the wire included,
under one send id that's the same on every physical request of it: beneath every handler, .NET's own handler sends a
request without a body again on a new connection when a pooled one closed before answering, which Levee can't turn off,
and the vendor then receives one attempt twice under one send id. Reconciliation matches the vendor's receipts by send
id, which needs the action's `SendIdHeader` (without it the vendor never sees the id); a vendor that bills a
transport's resend twice under one id is the one case the record can't prevent.

**Why:** In alpha.4.1 the record was the app's: an internal operation of its own, dispatched from Composition before the
call. Leaving it out compiled, and so did writing it after the vendor answered: in the alpha.5 trial one agent recorded
each lookup only once the vendor's answer came back, so a crash between the charge and the record loses the charge, and
the other rebuilt the shape from Levee's source. Every billed send needs the same record at the same two points, which
only the client knows (before the wire, and how the call ended), so it's Levee's. It costs two commits per billed send,
on a connection apart from the operation's, and the send waits for the first: a vendor that bills per call is already
the slow, costly step, and a record that can be lost is what reconciling an invoice can't use. A send whose record can't
commit isn't sent. Outside any operation's handler (an access policy, an admission, a hosted loop, a Tool's own work)
there's no operation or scope to hold the record to, and every such place is already the wrong one to send from, so the
send is refused, never sent unrecorded: an unrecorded billed send is what this closes. A test of the adapter alone
registers `Levee.Testing`'s in-memory recorder and asserts the record. A Host that registers a billed action doesn't start
against a database without the record's table and writers, as it doesn't start against one that doesn't hold, rather
than refusing at the first billed send. No rule, because nothing in the code says a
vendor bills, so leaving `Billed` off compiles whatever Levee holds, and the docs carry it. Not a fourth kind, which would
hold an action to one send across every runner: a billed send's repeat costs, it doesn't act twice. What a send costs is
apart from what it does: a vendor may hold a charge to its key and still bill each request. A connection's failure isn't
taken as proof nothing left, for the same reason .NET resends: a pooled connection that closed under a send may have
carried it, so its failure is answered, never sent again within the call.
