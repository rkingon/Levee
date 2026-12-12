---
status: built
release: 0.13.1
from: a consumer
---

# A billed send from a long step

Built: a long step's adapter sends a billed action, its record held to the process and the scope the step runs in, as an
operation's is. The record names the process (its input's type, or a held socket's source), the process's caller and its
scope, and the job where the process's end is recorded, so a discard says the send may have reached its vendor. It's
written in a short transaction of its own, opened as the process's caller and held to where the process was started,
whose first act is the run's hold (its attempt's lock, a held socket's claim): a run a rescuer has taken records and
sends nothing, and a record that rolls back at its commit sends nothing either. The connection the outcome is written
through is reached and checked against the transaction's target before the send, and the outcome is written there
however the send ends, after the step's end or a cancellation, needing no membership of its own. The send ends with the
step, whatever token the adapter passed, and is metered under the process's caller and scope, entered as a process, by
the record's id. Still refused: a hosted loop, an access policy, an admission, a Tool, a task a step left running and
work detached from one. `Billed` is apart from `Acts`: an action that changes the vendor's state still needs an
operation that declares `Effects.External`, so from a long step it's a billed read alone.

**Why:** a billed send's record was opened beside an operation's transaction, and a long step runs outside any, so the
send was refused there; a vendor call that runs for minutes and bills is exactly what a long step is for.

Not taken: holding a held socket's step to its job's attempt as well as its claim. The attempt's hold
(`levee_oxbow_hold_attempt`) holds only a transaction running as its job's own caller, and a socket's holder writes as
its connection's; held so, every write of the socket was refused as superseded. And the claim leaves no send to fence: the
send's record is written in a transaction whose first act holds the claim's row for share and refuses it unless it's
still this holder's and unexpired, so a holder whose claim lapsed with no successor yet, or was taken over, records
nothing and sends nothing, and no takeover commits while a record under the claim is being written. A test holds each
case: a live claim's send recorded and sent once, a lapsed one's and a replaced one's neither.
