# CLI

<!-- generated from the tool's command table, src/Levee.Cli/Cli.cs by tests/Levee.Docs.Tests: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Docs.Tests rewrites it. -->

`dotnet levee`, installed into the app's tool manifest and pinned, so every agent in the repo runs the same rules
([Quickstart](../quickstart.md)). `dotnet levee help` prints the same.

## brief

```sh
dotnet levee brief
```

What an agent reads before it designs anything: each need an app meets, the shape Levee has for it and its doc, then every rule's fix. This version's, from the tool itself.

## new

```sh
dotnet levee new <Name> [--surface http|mcp|both] [--no-jobs] [--composition] [--tool] [--output DIR]
                       [--package-source SOURCE] [--no-build] [--ask | --defaults]
```

An app with a project per role, wired to Levee, its tool pinned at the version that ran, restored and built: HTTP, MCP or both, with or without jobs, a Composition project and a Tool project. On a terminal, a missing name (or --ask) asks each choice, naming its flag, and prints the command that says it all; it never asks without one, or with --defaults.

## generate operation

```sh
dotnet levee generate operation <name> <Type> --access A --summary S (--scoped-by PROPERTY | --caller-scoped | --unscoped | --platform)
                                [--writes --idempotency idempotent|conflicts|none] [--result TYPE] [--errors CODE,...]
```

The contract, its handler and a catalog test, in the app's Contracts, Application and Test projects.

## generate adapter

```sh
dotnet levee generate adapter <Vendor> --port IPORT --transport http --acts reads [--billed] [--write]
                              [--project ADAPTERS] [--tests TESTS] [--no-build]
```

A vendor's adapter of a port, read from its build: the typed client, the adapter, its setup and selection, and a test over a fake of the vendor's wire. Previews the diff until --write; never overwrites.

## catalog

```sh
dotnet levee catalog [PROJECT | ASSEMBLY | DIRECTORY] [--no-build] [--json | --write]
```

Every operation a Host (by default, the app's one Host) can see, read from its build. --json prints the catalog as it's published; --write publishes it, to catalog.json beside the project.

## diff

```sh
dotnet levee diff [PROJECT] [--no-build] [--json]
```

The project's build (by default, the app's one Host) against the catalog.json beside it: fails on every change it doesn't record, naming each that strands a client or a queued job, with its fix.

## check

```sh
dotnet levee check [DIRECTORY] [--json]
```

Every LEVEE rule the app breaks, project by project: compiles everything once without the analyzers, then analyzes each project alone, so one project's errors never hide another's.

## explain

```sh
dotnet levee explain [LEVEEnnn]
```

A rule's why, the shape it refuses and the shape to write instead; every rule, without an id.

## db schema

```sh
dotnet levee db schema [--jobs] [--schema S]
```

The owner's DDL: Levee's functions and audit (and Oxbow's tables, held to who enqueues).

## db jobs-guard

```sh
dotnet levee db jobs-guard [--schema S]
```

What holds Oxbow's queue to who enqueues, for an install from before 0.0.1-alpha.5.

## db isolate

```sh
dotnet levee db isolate <table> <column> [--type TYPE] [--schema S]
```

A table's row-level security policy.

## db share

```sh
dotnet levee db share <table> [--schema S]
```

A table every scope reads and only platform operations write.

## db child

```sh
dotnet levee db child <table> <key> <root> <root-key> <column> [--schema S]
```

A child table held to its root's scope.

## db grants

```sh
dotnet levee db grants <role> [--jobs-role JOBS] [--schema S]
```

What the app's runtime role needs (and, with jobs, enqueuing alone; the jobs role, Oxbow's worker).

## db drain

```sh
dotnet levee db drain <role> [--schema S]
```

What the product-event drains' own role needs: the audit, every scope's, and their cursors.

## version

```sh
dotnet levee version
```

The tool's version.
