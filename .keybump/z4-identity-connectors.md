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

## Levee
- **`Caller.StaffDelegate`, `IStaffDelegatePrincipal` and `Consent.Staff`** name a client the platform's staff connect,
  which arrives in 0.18.1: nothing in 0.18.0 makes one
  ([Staff through any MCP client](docs/sign-in.md#staff-through-any-mcp-client)).

## Levee.Identity.Host
- **`Identity:Issuer` read where `o.Issuer` isn't set**, so taking third-party clients is `o.ThirdPartyClients()` and the
  setting ([Third-party clients](docs/sign-in.md#third-party-clients)).
- **A client's permissions follow its resource's words:** a third-party client kept before a resource offered a word is
  let ask for it, as one made since is.

## Levee.Analyzers
- **LEVEE044 and LEVEE180 know the staff delegate's record**, for 0.18.1's staff connections.

## Docs
- **The decision [third-party clients taken with fewer pieces](docs/decisions/third-party-clients-with-fewer-pieces.md),
  built.**
