---
bump: minor
---

## Levee
- **A credential's access words, held by the dispatcher:** a caller that's an `IAccessLimitedPrincipal` (an API key, a
  registered client) runs only operations whose access it was given (`access.not_granted`), and, scoped, only in its own
  scope key whole or in no scope (`scope.violation`), whatever the policy grants. A job or a process it enqueues keeps the
  limit and runs held to it ([decision](docs/decisions/a-credential-held-to-its-access-words.md)).

## Levee.Identity
- **`ScopedClientAsync` and `PlatformClientAsync` take the access words** the client is registered for; its token carries
  them as `levee_access` claims, never as OAuth scopes. Registered clients may revoke their tokens.

## Levee.Analyzers
- **[LEVEE044](docs/rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)** holds a
  client's record to `(string Subject, string ScopeKey, IReadOnlySet<string> Access)` and the platform's to
  `(string Subject, IReadOnlySet<string> Access)`, each an `IAccessLimitedPrincipal` whose `Access` is the positional
  parameter's own property.

## Docs
- **Deploying:** a worker that runs jobs is upgraded before the Hosts that issue keys or register clients with access, so
  no worker from before runs a limited caller's job without its limit.
