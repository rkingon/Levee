---
bump: major
---

## Upgrading
- **A token endpoint written with a raw space, a letter outside ASCII, a `%` that begins no escape, or a fragment stops
  the Host at the start,** where .NET escaped or dropped it as it sent: write the setting the way the vendor documents
  it, percent-encoded and with no fragment.

## Levee.Http
- **A code's exchange names the redirect URI exactly as written** in `AuthorizationCodeClient`, not .NET's canonical
  form of it (a host's case, a default port, an escape), so a vendor comparing it byte for byte with the authorization
  request's takes the code.
- **A token request is written to the token endpoint's path and query exactly as given,** an authorization code's and a
  client-credentials token's: dot segments, escapes and empty segments kept, and a colon in the first segment sent as a
  path. A token endpoint with a fragment, or a character a request carries only escaped, stops the Host at the start
  ([decision](docs/decisions/an-authorization-code-exchanged-exactly-as-registered.md)).

