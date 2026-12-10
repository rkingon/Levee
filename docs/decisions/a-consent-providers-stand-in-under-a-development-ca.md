---
status: held
release: 0.12.1
from: a trial
---

# An OAuth provider's stand-in under a development CA

Held for 0.13: [a provider's stand-in](a-providers-stand-in-in-development.md) is trusted by the provider's own
`SocketsHttpHandler`, while an authorization-code provider's token endpoint is Levee's alone, reached by no handler of the
app's ([a user's consent](../connections.md#a-users-consent)). Whether a code's exchange and its refreshes reach a stand-in
whose CA only that handler trusts, or the CA must be one the machine trusts, isn't said or tested.

**Why:** the token endpoint's transport is held from the app's configuration on purpose; letting a development CA reach it
is a change to that pipeline, and a test of it a handshake of its own.
