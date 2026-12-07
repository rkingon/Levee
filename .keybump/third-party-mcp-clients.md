---
bump: patch
---

## Upgrading
- **Third-party clients are opt-in:** an app that doesn't call `o.ThirdPartyClients()` changes nothing. One that does deploys
  this release to every replica of its identity provider first, then turns them on, so no replica issues a person's token
  to a client a newer one made.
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

## Levee.EntityFrameworkCore
- **`LeveeAuditRecord.Client`:** the third-party client a delegate's write was made through.

## Levee.Analyzers
- **LEVEE044 knows the delegate's shape:** `(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) :
  Principal(Subject), IDelegatePrincipal`, each of its credential's values the positional parameter's own.

## Docs
- **[Third-party clients](docs/sign-in.md#third-party-clients)**, and why an MCP server apart from the identity provider is
  held.
