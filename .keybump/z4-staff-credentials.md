---
bump: minor
---

## Levee.Identity.Host
- **Staff take the credentials they ask for:** the provider's Credentials page (`o.Paths.Pages.Credentials`,
  `o.Pages.Credentials<T>()`) lists the API keys and registered clients a staff member asked for (`levee.keys.issue`,
  `levee.clients.issue`), and takes one, its secret shown once on that answer and never to the caller, or declines it:
  for them alone, freshly signed in under a live grant; a receipt answers that page alone, never an in-process call as
  another staff principal
  ([A credential staff take](docs/sign-in.md#a-credential-staff-take)).
