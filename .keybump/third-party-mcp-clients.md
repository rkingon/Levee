---
bump: patch
---

## Upgrading
- **Third-party clients are opt-in:** an app that doesn't call `o.ThirdPartyClients()` changes nothing. One that does deploys
  this release to every replica of its identity provider first, then turns them on, so no replica issues a person's token
  to a client a newer one made.
- **A Host that takes third-party clients starts only with a `[SignedIn(Caller.Delegate)]` record** where it marks its
  others; without one, every delegate's call was refused.
- **The audit has a `client` column**, made by the Tool's next run of Levee's schema: null for every record but a
  delegate's.

## Levee
- **`[SignedIn(Caller.Delegate)]` and `IDelegatePrincipal`:** a third-party client acting for a member, held to the
  partition and the access words they consented to; the audit names the client beside the member
  ([Sign-in](docs/sign-in.md#third-party-clients)).
- **`IConsents`:** a person's consents, listed and revoked by their own unscoped operations.

## Levee.Identity
- **Third-party clients a member consents to:** `o.ThirdPartyClients()` and `.LeveeResource(name, access)` on an endpoint
  (an MCP server), per the MCP authorization specification: protected-resource metadata and a 401 naming it, discovery
  from the issuer alone, client metadata documents fetched through a tenant's endpoint's checks, dynamic registration
  opt-in, a consent page and a connected-apps page, and a token bound to its one resource
  ([Sign-in](docs/sign-in.md#third-party-clients)). An MCP tool a delegate wasn't consented to answers 403
  `insufficient_scope`, naming the word.
- **A loopback redirect matches on any port** (`http://127.0.0.1` and `http://[::1]`, as RFC 8252 has it, and
  `http://localhost`, which it discourages), so a local client listening on a new port each run connects; every other
  redirect is held exactly.
- **`t.PartitionNames(partition => new <YourNamePartition>(partition))`:** the consent page and Connected apps name a
  member's partitions by the app's own read, sent in each, the key where it names none.
- **`ThirdPartyClients(..., localhost: builder.Environment.IsDevelopment())`:** a client's metadata document served from
  this machine, in Development alone with the provider on loopback; the loopback refusal's Fix names it.

## Levee.EntityFrameworkCore
- **`LeveeAuditRecord.Client`:** the third-party client a delegate's write was made through.

## Levee.Analyzers
- **LEVEE044 knows the delegate's shape:** `(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) :
  Principal(Subject), IDelegatePrincipal`, each of its credential's values the positional parameter's own.

## Docs
- **[Third-party clients](docs/sign-in.md#third-party-clients)**, and why an MCP server apart from the identity provider is
  held: an MCP server over HTTP as each request's caller, the delegate's record (`ConnectedApp`), `IConsents`' operations
  and a partition's name, compiled; developing a connector over https; and why a delegate reaches no sub-scope yet.
