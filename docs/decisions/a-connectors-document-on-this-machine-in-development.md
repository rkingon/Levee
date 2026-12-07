---
status: built
release: 0.9.1
from: a trial
---

# A client metadata document served from the developer's machine

Built: `o.ThirdPartyClients(..., localhost: builder.Environment.IsDevelopment())` fetches a client's metadata document from
loopback, as `AddLeveeEndpointProvider<T>(localhost: true)` reaches a tenant's endpoint there. It's Development's alone,
with the issuer and every address the Host listens on loopback, and refused at start anywhere else, Testing included. The
loopback refusal names it in its Fix. Every other check of the fetch holds: https, no redirect, 5 KB, its deadline.

**Why:** a connector built beside the Host serves its document from the same machine, and the only way through was a
public tunnel or dynamic registration, which skips the document path the connector ships with. Held to the provider being
on loopback too, so the exception is a developer's machine talking to itself.
