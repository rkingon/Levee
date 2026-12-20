---
status: held
release: 0.12.1
from: a trial
---

# An OAuth provider's stand-in under a development CA

Held: an authorization-code provider's token endpoint is reached by Levee's own transport alone, no handler of the
app's ([a user's consent](../connections.md#a-users-consent)), and it validates the endpoint's certificate as .NET does
by default, against the machine's trusted roots. So a code's exchange and its refreshes reach a stand-in whose CA the
machine trusts (`dotnet dev-certs https --trust`, or the CA added to the system's store), and never one whose CA only
the provider's own `SocketsHttpHandler` trusts, as [a provider's stand-in](a-providers-stand-in-in-development.md) may
([Connections](../connections.md)).

**Why:** the token endpoint's transport is held from the app's configuration on purpose, so no handler of the app's
hands a spent refresh token to the wire again; a development CA named in the app's settings would be a way into that
pipeline, while trusting it on the machine is the developer's own act and reaches nothing deployed.
