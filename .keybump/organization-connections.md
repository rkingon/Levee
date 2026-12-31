---
bump: patch
---

## Upgrading
- **An app's own consent page (`o.Pages.Consent<T>()`), where the Host calls `t.ParentConnections()`:** a member's state may now have no partition `Chosen`, with `Words` and `Omitted` empty. Render it as a choice still to make; a page that reads the chosen one with `First(p => p.Chosen)` throws. Levee's own page needs nothing.
- **`t.SubscopesOnly(...)`, if you turn it on:** every Host serving sign-in on 0.33.1 first. No migration, and nothing else to run.

## Levee.Identity.Host
- **With `t.ParentConnections()` on, the consent page chooses nothing for the member.** They pick a project, one of its sub-scopes or an organization, and see what the client gets there before Allow appears. What they last connected the client to starts chosen when they connect it again. An Allow with nothing shown, from an app's own page, grants nothing and comes back with its choice shown ([the decision](docs/decisions/a-consent-that-chooses-nothing.md)).
- **`t.SubscopesOnly("live", "test")`:** as `t.Subscopes(...)`, the partition itself never offered, for an app that runs no work there ([A sub-scope](docs/sign-in.md#a-sub-scope)).

## Levee.Mcp
- **A client connected to a whole organization isn't asked which.** It's never told the organization's key, so a tool at an organization's level is listed to it without that input, and a call that names none runs at its connection's. One naming another organization is still refused (`scope.parent`), and every other caller sees the input as before ([MCP](docs/clients.md#mcp)).
