---
bump: minor
---

## Levee
- **`Error.FromResponseAsync(response, ct)`: a sender of the app's own reads the platform's failure back as its error.**
  A remote MCP server's `Send` and `List` (or any sender over the app's own `HttpClient`) had only `Error.Of`, which
  refuses `internal`, so a Host's bug reached the agent as another kind, or a throw, its trace lost. It's the reader
  `Levee.Client` uses: a problem agreeing with its status is the platform's kind, code, fields and trace, `internal`
  included; a 401 or 403 with no body (the Host's authentication refusing an expired key before any operation reads it)
  is `unauthenticated` or `access.not_granted`, the caller's to fix, never something to try again; anything else (a
  proxy's page, a body that breaks off, one past 1 MiB, the most taken to parse) is `platform.unreachable`; each keeps
  `Retry-After` ([MCP options](docs/clients.md#options)). A read broken off as the caller's token is cancelled throws
  that cancellation.

## Levee.Client
- **A 401 or 403 with no body is `unauthenticated` or `access.not_granted`,** where it was `platform.unreachable`, and a
  failure's body past 1 MiB is `platform.unreachable`, held no further: the client reads a failure as
  `Error.FromResponseAsync` does. So a web's htmx region whose platform refuses no one by its status alone (an `/ops`
  marked `.LeveeResource(...)`) goes to sign in, the app's `SignInAgain` page where it names one, and back, where it showed
  the platform unavailable.

## Levee.AspNetCore
- **`GET /ops` lists an operation whose metadata repeats or shares a name:** an `AllowMultiple` metadata attribute put on
  twice, or two whose names differ only by namespace (or by the `Attribute` suffix), failed the whole listing. Each is
  now an object under a key of its own: its short name as before where no other on the operation shares it, else its
  full name; one put on more than once is `Name#1`, `Name#2`, in the order it's declared. Every listing that answered
  before answers the same.

## Docs
- **operations.md says what `GET /ops`' `metadata` holds; clients.md shows a remote MCP server's `Send` and `List`.**
