---
bump: minor
---

## Levee
- **`Error.FromResponseAsync(response, ct)`: a sender of the app's own reads the platform's failure back as its error.**
  A remote MCP server's `Send` and `List` (or any sender over the app's own `HttpClient`) had only `Error.Of`, which
  refuses `internal`, so a Host's bug reached the agent as another kind, or a throw, its trace lost. It's the reader
  `Levee.Client` uses: a problem agreeing with its status is the platform's kind, code, fields and trace, `internal`
  included; anything else (a proxy's page, a body that breaks off, one past 1 MiB, never read further) is
  `platform.unreachable`; either keeps `Retry-After` ([MCP options](docs/clients.md#options)).

## Levee.AspNetCore
- **`GET /ops` lists an operation whose metadata repeats or shares a name:** an `AllowMultiple` metadata attribute put on
  twice, or two whose names differ only by namespace (or by the `Attribute` suffix), failed the whole listing. Each is
  now an object under a key of its own: its short name as before where no other on the operation shares it, else its
  full name; one put on more than once is `Name#1`, `Name#2`, in the order it's declared. Every listing that answered
  before answers the same.

## Docs
- **operations.md says what `GET /ops`' `metadata` holds; clients.md shows a remote MCP server's `Send` and `List`.**
