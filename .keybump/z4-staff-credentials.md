---
bump: minor
---

## Levee.Identity.Host
- **Staff take the credentials their clients ask for:** the provider's Credentials page (`o.Paths.Pages.Credentials`,
  `o.Pages.Credentials<T>()`) lists the API keys and registered clients a staff member's client asked for
  (`levee.keys.issue`, `levee.clients.issue`), and takes one, its secret shown once on that answer and never to the client,
  or declines it: for them alone, freshly signed in under a live grant, while the connection that asked still stands; a
  receipt answers that page alone, never an in-process call as another staff principal
  ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).
