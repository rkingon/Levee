---
status: declined
release: 0.0.1-alpha.6.1
from: a consumer
---

# The Host's start refusing an unverified TLS connection to the database outside Development

Declined: TLS is the connection string's. A deployment that verifies the server names it there,
`SSL Mode=VerifyFull;Root Certificate=<the hosting's bundle>`, and the app's own composition refuses a connection string
without it, where it knows how its hosting is reached.

**Why:** a connection without verified TLS is right for some deployments: a Unix socket, a sidecar proxy that holds TLS
itself (a cloud SQL proxy), a database on the same host. A start check couldn't tell them from a mistake, so it would be
switched off where it's wrong, and then hold nothing. Nor is it code that compiles wrong: the connection string is
configuration, and the hook is the app's, which already chooses the data source.
