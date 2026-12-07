---
status: built
release: 0.9.0
from: the maintainer
---

# No private destination for a tenant's endpoint

Built: as each connection is made, every address a tenant's endpoint's host resolves to is judged, and one refused refuses
the send (`provider.destination_refused`, never retried): loopback, private, link-local, CGNAT, `240/4`, multicast,
unspecified, the cloud's metadata, unique-local, and IPv6 forms of IPv4. The transport is Levee's own: no redirect, proxy,
cookie, client certificate, HTTP/3, handler of the app's or default header of its client. Loopback is reached only with
`localhost: true`, which the Host refuses to start with outside Development, Testing included. `Levee.Testing`'s
`AddLeveeEndpointResolver()` answers a host for a test, beside the faked wire, which judges each send as production would.

**Why:** a tenant's URL is the tenant's to choose, so without the check it reaches whatever the platform can: its metadata
service, its database, a neighbour's. Judged at connect, not as it's saved, since a name can answer a public address when
it's saved and a private one after. Even in Development only loopback is excepted, so a private address is never a habit.
