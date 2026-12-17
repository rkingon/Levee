---
bump: major
---

## Upgrading
- **A Host that adds an external sign-in scheme declares external logins:** `auth.AddGoogle(...)` (any scheme with a
  display name) on a Host whose `host.Identity(o => ...)` doesn't declare `o.SignIn.ExternalLogins()` fails the build
  where it sees the scheme added (LEVEE280) and, added out of its sight, no longer starts, its message naming the scheme
  and the fix. Under 0.17 the scheme had no page to reach it, and every request it was asked for, under
  `dotnet levee dev` each one, failed on its unset options. Declare them, or take the scheme out
  ([External logins the app supplies](docs/sign-in.md#external-logins-the-app-supplies)).
- **`Identity:Issuer` is the issuer where `o.Issuer` isn't set:** a Host whose configuration sets it, and whose code
  didn't read it, now issues its tokens under it, as a Host that reads it already did; a web's provider address and
  every client's keep working where it's the Host's own public address. Leave `o.Issuer` set where the app sets it.
- **Staff's connections come after every validator and worker:** before any Host takes them (`t.Staff()`), every Host
  that validates or introspects Levee's tokens, and every queue worker, runs 0.18: an earlier Host doesn't hold a staff
  delegate's token to its connection ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).

## Levee
- **`Caller.StaffDelegate` and `IStaffDelegatePrincipal`:** a third-party client the platform's staff connected, acting
  for them: no membership and no scope, held to the access words they selected, its `Kind` an operator's. The app marks
  its record `[SignedIn(Caller.StaffDelegate)] (string Subject, string Client, IReadOnlySet<string> Access)`, and the
  generated mapping binds it to the connection its token carries; the audit names the client beside the staff member,
  and an operation's span carries it as `levee.client`, a read's as a write's
  ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).
- **A staff delegate queues nothing of its own:** a job it enqueues, or a process it starts, is refused,
  `staff.connection_queued`, the write rolled back; the same write from the staff's own session queues as before.
- **`Consent.Staff`:** a person's staff connection, listed beside their consents with no partition.

## Levee.Identity.Host
- **Staff connect any MCP client:** `o.ThirdPartyClients(t => t.Staff(...))` and `.LeveeStaffAccess(words)` beside a
  resource's mark. Each connection begins with a sign-in made for that very request, whatever the client asked, by staff
  the app's decision admits as `SignInAs.Staff` under the platform's grant; the consent page offers the words the client
  asked of those the resource offers staff, a write's never selected for them, and a client asking none is offered the
  reads alone. It lasts an hour from that sign-in with no refresh token, unless `s.Duration` and `s.Refreshes(lasting)`
  say otherwise, both bound to the connection as it's granted; it's held to its grant and its connection on every use,
  and listed and revoked on Connected apps ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).
- **`Identity:Issuer` read where `o.Issuer` isn't set**, so taking third-party clients is `o.ThirdPartyClients()` and the
  setting ([Third-party clients](docs/sign-in.md#third-party-clients)).
- **A client's permissions follow its resource's words:** a third-party client kept before a resource offered a word is
  let ask for it, as one made since is.

## Levee.Analyzers
- **LEVEE044 and LEVEE180 know the staff delegate:** its record's shape, and a Host taking staff's connections with no
  record for them fails the build with the record's shape as its fix. **LEVEE020** refuses `LeveeDelegation.Bound` written
  by hand.

## Docs
- **[Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)**, and the decisions
  [staff through any MCP client](docs/decisions/staff-through-any-mcp-client.md) and
  [third-party clients taken with fewer pieces](docs/decisions/third-party-clients-with-fewer-pieces.md), built.
