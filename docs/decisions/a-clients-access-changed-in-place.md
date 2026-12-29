---
status: built
release: 0.29.0
from: apps
---

# A registered client's access words changed without revoking it and handing its server a new secret

Built: `IRegisteredClients.ChangeAccessAsync(id, add, remove, ct)`, in the write that may revoke the client (a scope's, an
organization's member's at its level), `ChangeAccessAsync(CredentialTarget, ...)` from a platform write, and
`levee.clients.change_access` for staff (destructive, no receipt). It names words to add and words to remove, never a whole
set, so two changes at once never undo each other, and only the added words are held to the caller, as an issuance is: a
member narrows a client someone with more issued. Never left with none: revoke it instead. A removal raises the row's
generation, which every token carries and is held to wherever it's used, so a token issued before is refused as a revoked
client's is, and a word removed and added back never revives it; an addition arrives with the next token. A token request
activates the row only while it holds the words and generation its admission was asked against, else it reads and asks
again, so no token carries a word the app didn't admit. A Host from before 0.29.0 issues a changed client no token and
honors none of a narrowed one's tokens: edit clients once every Host runs 0.29.0.

**Why:** the only way to change what a client may do was to revoke it and register another, which hands its server a new
id and secret for what is a change of permission, not of credential. Apps ended up building that rotation themselves.

Not taken:
- **Narrowing each token to the row's current words where it's used:** a stream or a resource server would then carry
  authority the client no longer has until it next asked; refusing the token, as OAuth's `invalid_token` says, makes the
  client take a fresh one at once.
- **A whole new set of words:** two changes at once would lose one, and the caller would be held to every word it re-states,
  so it couldn't narrow a client holding words it lacks.
