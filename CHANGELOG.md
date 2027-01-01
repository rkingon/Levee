# Changelog

## 0.34.0 (2026-12-31)

One Levee platform connected to another. `dotnet levee connect` writes a typed client of the operations another platform grants this app, its failure codes and its subscriptions included, into the Adapter project, and its adapter answers in the app's own words.

**Upgrading:**

- **Bump the `levee` tool and the packages together:** an older tool can't read a catalog that has the new `[Secret]` and
  `[Personal]` marks.
- **Run `dotnet levee catalog --write` once, in the same change,** where a contract marks a member `[Secret]` or
  `[Personal]`: it publishes the marks, and an app connected to this platform then has them on its client's types. Until
  then `dotnet levee diff` and `check` fail, naming each mark the catalog doesn't record. None is breaking.

No migration.

### Levee
- **LEVEE130 takes a `Guid` send id's text** (`sendId.ToString()`, `$"{sendId}"`) where text is taken, so an operation that
  carries a `Guid` reaches an action keyed by a string without changing its contract.

### Levee.AspNetCore
- **`GET /ops/catalog`:** the operations `GET /ops` lists the caller, as `catalog.json` has them, every type they reach
  included. It moves with `o.Paths.Operations`.

### Levee.Cli
- **`dotnet levee connect <Platform> --url URL`:** another Levee platform's operations as a typed provider client in the
  Adapter project, written from the catalog it serves the app's OAuth client there: a method per operation, its records,
  its failure codes, its subscriptions as streams, and the client credentials that call it. Run again it says what the
  platform changed and takes it; `--check` fails CI on a change not taken; `--catalog FILE` connects to a platform whose
  Levee doesn't serve its catalog yet ([Another Levee platform](https://github.com/rkingon/Levee/blob/main/docs/providers.md#another-levee-platform)).
- **`catalog.json` says which members are `[Secret]` or `[Personal]`** (`"secret": true`), which a connected client's types
  are then marked as. `dotnet levee diff` names a mark added or gone, never as breaking.

### Levee.Http
- **`[Provider("billing", Platform = true)]`:** a provider that is another Levee platform, on the contract's own wire.
  `ProviderRequest.Watch(operation, input)` opens a subscription, `reply.Answer<T>()` reads a result with the failure the
  platform said, and `reply.Items<T>()` reads a subscription's items. `connect` writes all three.
- **`answer.MapRefusals(e => ...)`:** the other platform's failures in the app's own codes, in its adapter; one it doesn't map
  is `provider.unexpected_response`.
- **A platform's stand-in answers only the operations it writes,** and `Vendor.Refuses(Error.NotFound(code, message))` answers
  as the platform refusing would.

## 0.33.1 (2026-12-31)

A connection to a whole organization, picked by its member and usable from its first call. The consent page chooses nothing for them, an app may offer a partition's sub-scopes without the partition, and an MCP client connected to an organization isn't asked which one it is.

**Upgrading:**

- **An app's own consent page (`o.Pages.Consent<T>()`), where the Host calls `t.ParentConnections()`:** a member's state may now have no partition `Chosen`, with `Words` and `Omitted` empty. Render it as a choice still to make; a page that reads the chosen one with `First(p => p.Chosen)` throws. Levee's own page needs nothing.
- **`t.SubscopesOnly(...)`, if you turn it on:** every Host serving sign-in on 0.33.1 first. No migration, and nothing else to run.

### Levee.Identity.Host
- **With `t.ParentConnections()` on, the consent page chooses nothing for the member.** They pick a project, one of its sub-scopes or an organization, and see what the client gets there before Allow appears. What they last connected the client to starts chosen when they connect it again. An Allow with nothing shown, from an app's own page, grants nothing and comes back with its choice shown ([the decision](https://github.com/rkingon/Levee/blob/main/docs/decisions/a-consent-that-chooses-nothing.md)).
- **`t.SubscopesOnly("live", "test")`:** as `t.Subscopes(...)`, the partition itself never offered, for an app that runs no work there ([A sub-scope](https://github.com/rkingon/Levee/blob/main/docs/sign-in.md#a-sub-scope)).
- **The consent page's own words:** an Allow for a choice the page hadn't shown says so, rather than that something changed; and projects reached through an organization are headed as one project each.
- **Connected apps:** each Revoke button is named by where its connection acts, so a screen reader tells two of one client apart.

### Levee.Mcp
- **A client connected to a whole organization isn't asked which.** It needn't know the organization's key: a tool at an organization's level is listed to it without that input, and a call that names none runs at its connection's. One naming another organization is still refused (`scope.parent`), and every other caller sees the input as before ([MCP](https://github.com/rkingon/Levee/blob/main/docs/clients.md#mcp)).
