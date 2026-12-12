---
bump: minor
---

## Upgrading
- **A web that references more than one Contracts project (the app's and a module's) types its client by
  `LeveeWebCatalog.Catalog`, refused otherwise (LEVEE188):** write `using Levee.Generated;` and
  `services.AddLeveeClient(LeveeWebCatalog.Catalog, http => ...)` in place of one Contracts project's
  `LeveeCatalog.Catalog`; a shared Web project that registers the client takes the catalog as a parameter, each web
  passing its own. A web referencing one Contracts project may keep its registration; `generate web` now writes the new one.

## Levee
- **A Contracts project's catalog (and a web's) holds a public job whose discard is internal:** the discard, internal to
  the platform, is in no client's catalog, and the catalog no longer refuses to be made for it; the platform's still
  refuses a discard that isn't an operation.

## Levee.Analyzers
- **A web's client sends a module's operations beside the app's:** a Web project that runs is generated
  `LeveeWebCatalog.Catalog` (`Levee.Generated`), the public operations of every Contracts project it references,
  composed from the catalog each publishes; an operation two of them name fails the web's build (LEVEE103). A client
  given one Contracts project's catalog where the web references several is refused (LEVEE188), and LEVEE002, LEVEE008
  and LEVEE012 tell a web to register `LeveeWebCatalog.Catalog`, a shared Web project the catalog its web passes. See
  [Webs](docs/web.md#a-modules-operations).

## Levee.Cli
- **`generate web` registers the web's client with `LeveeWebCatalog.Catalog`,** so a module's Contracts the web
  references is sent through it too.

## Docs
- **[Webs](docs/web.md#a-modules-operations):** a module's operations sent through the web's one client, and the shared
  Web project's registration taking the catalog from each web; LEVEE188 in [the rules](docs/rules.md).
