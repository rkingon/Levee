---
status: built
release: 0.9.1
from: a consumer
---

# Third-party MCP clients (Claude's and ChatGPT's connectors) acting for a member

Built: `o.ThirdPartyClients()` on `AddLeveeIdentity`, with an https issuer, and `.LeveeResource(name, access)` on each
endpoint a client may get a token for. The MCP authorization specification (2026-07-28) is followed: protected-resource
metadata (RFC 9728) and a 401 naming it, discovery (RFC 8414) told from the issuer alone, client metadata documents
fetched through a tenant's endpoint's outbound checks, dynamic registration (RFC 7591) opt-in, PKCE with S256, and a
token bound to its one resource (RFC 8707), refused anywhere else. The member consents on Levee's page to a set of access
words their role grants, in one partition; the token is the app's `[SignedIn(Caller.Delegate)]` record, held to them as a
key is, and the audit names the client beside the member. Consents are listed and revoked on a page and through
`IConsents`, revoked at once with their tokens; a member removed from the partition loses them.

**Why:** every app that serves MCP converges on the same shape, and each part is easy to get wrong alone: a client id
fetched from anywhere, a redirect matched loosely, a token taken by every resource, a consent wider than its member. An
app that doesn't take them pays for and exposes none of it. Dynamic registration stays off by default, since anyone may
then make a client named anything; the specification now prefers metadata documents. A tool a token wasn't consented to
answers 403 `insufficient_scope`, so a client can ask for more.
