---
bump: minor
---

## Levee.Cli
- **`dotnet levee brief` prints an index, and `--need <name>` each entry:** every need on one line, its name and what to
  write for it; `--need` prints its entry, every shape for the need (Levee's, and in an app its own and its modules'), each
  with the section to read before writing it. Above the index, where what every need sits in is read; the inlined model,
  the entries and the rule list are no longer printed whole, so the brief has no ceiling
  ([the brief grows without a ceiling](docs/decisions/the-brief-grows-without-a-ceiling.md)). The command, said once
  above the rows, keeps the Host and `--no-build` it was run with; a need's name is its anchor on
  [the needs page](docs/reference/needs.md).
- **`levee new`'s `AGENTS.md`:** reads the index first, then `dotnet levee brief --need <name>` before writing a need.
  An app scaffolded before can say the same.

## Levee
- **The brief's shapes trimmed in 0.14.0 to fit are whole again:** a quota's, an inbound source's, a feed's, a write held
  to a root it read, a module's.

## Levee.EntityFrameworkCore
- **`[ModuleModel]` is briefed again:** a module's tables in the app's one context, applied by `modelBuilder.MapModules()`.
  The owner's, a data source's and a parent's isolation shapes are whole again.

## Levee.Identity
- **A tenant's provider's client secret is briefed again** (`AddLeveeSchemeSecrets`), and a first sign-in it provisions
  and the Tool's setup whole again.

## Levee.AspNetCore
- **The development sign-in's and an external provider's shapes are whole again** in the brief.

## Levee.Web
- **`LeveeSignIn`'s shape is whole again** in the brief.

## Levee.Analyzers
- **The Adapter role's description** names a module's `[ModuleModel]` and `modelBuilder.MapModules()` again.

## Docs
- **The needs page** says each need's name for `brief --need`, and the quickstart shows reading an entry.
