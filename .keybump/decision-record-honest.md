---
bump: patch
---

## Levee.Cli
- **`dotnet levee docs` says what superseded a decision:** a decision a later one supersedes reads `superseded by`
  (or `partly superseded by`) its successor, on the decision itself and in `decisions` and `decisions/why-not`, so an
  agent reading an old hold no longer takes its advice as current. `decisions/levee-package-prefix-reservation.md`
  says where it moved.

## Docs
- **The decision record, honest:** every decision a later one supersedes opens with what superseded it, whole or in part,
  its status kept as history, and the site's decisions page names the successor beside it; a check refuses one that
  doesn't. Overtaken holds are restated: built (a person signed in from a command line with no web, 0.16.0; several webs
  registered by the Tool, 0.14.0; development sign-in codes, captured in dev's inbox, 0.16.0), narrowed (a quota's limit
  per client), or given their current reason (Oxbow's client-only mode; `StartAsync`'s one refusal, thrown). New: a
  Host that declares no sign-in method signs no person in (declined); every start refusal an upgrade answers, folded into
  one `Fix:` (held). Stale text in held decisions reworded, and the `Levee.` package prefix reservation moved to
  RELEASING.md.
- **A sign-in feature is a port an external provider can satisfy, or says it's Levee.Identity's alone:** a principle.
- **Public MCP tools:** a compiled example of a tool the product names, in its Projection, sending its operation
  through the `Dispatcher` and answering a failure with `ProblemView.From` ([Clients](docs/clients.md#public-mcp-tools)).
- **An authorization-code provider's stand-in needs a certificate the machine trusts:** its token endpoint is reached on
  Levee's own transport, never the provider's handler ([Connections](docs/connections.md)).
- **A Composition change needs a restart** under `dotnet levee dev` ([Known limits](docs/dev.md#known-limits)).
