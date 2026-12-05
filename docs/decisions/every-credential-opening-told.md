---
status: built
release: 0.0.1-alpha.6.12
from: a consumer
---

# Every open of a sealed credential told to the app

Built: `ICredentialOpenings`, registered where the app composes, is told a `CredentialOpening` for every sealed credential
Levee opens or tries to: at a send (its provider, action, operation, scope and caller) and as a vendor's delivery is
accepted (its source and the connection's own caller), each with its root, schema, table, key and column, and its outcome
(`Opened`, `Unreadable`, `Unavailable`), judged as what opened it uses it; never the credential. It's told off the send's
path: never awaited, with none of the send's context, every hook in turn in one DI scope within
`LeveeOptions.CredentialOpeningTimeout`; a hook that throws or overruns is logged, and the send stands.

Not taken: a fail-closed mode, where the send waits for the hook and is refused when it fails. It puts the hook back on the
send's path, and an app that must record before it sends records through an operation of its own.

**Why:** an app keeping tenants' credentials answers "who used this connection's key, and when" to its tenants and its
auditors, and couldn't: the open is Levee's, inside the send. The record is the app's to keep (where, for how long), so
it's a hook, as [`IOperationOutcome`](operation-result-in-outcomes.md) is.
