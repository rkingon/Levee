---
bump: minor
---

## Upgrading
- **The app is its solution:** every CLI command reads the app's projects from the `.slnx` at its root, so a project it
  doesn't list is no part of the app: `dotnet sln add` one `dev`, `diff` or a `generate` should find
  ([the decision](docs/decisions/the-app-is-its-solution.md)).
- **A Tool scaffolded before reads its settings only from where it's run:** to read its `appsettings.json` and
  `appsettings.Development.json` wherever it runs (a deploy, a shell), add
  `<None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />` to its project and build its host with
  `Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory })`.
  `dotnet levee dev` now runs it from its own directory, so under `dev` its settings are read either way.
- **An app scaffolded before has no EF design package:** `dotnet add src/<YourApp>.Adapters package Microsoft.EntityFrameworkCore.Design --version 10.0.15`
  (`PrivateAssets="all"`), since an unpinned one resolves a release `net10.0` can't run.

## Levee.Cli
- **`dotnet levee dev tool -- <args>`:** the app's Tool run as `dev` runs it, against the database dev made, as its
  owner with the Hosts' logins, in Development, passed what follows `--`; refused, with `dotnet levee dev` as the fix,
  until dev has set that database up ([in development](docs/postgres.md#in-development),
  [the decision](docs/decisions/dev-tool-runs-the-tool-as-dev-does.md)).
- **Under `dotnet levee dev` the Tool reads its own settings and is heard:** it runs from its project directory, each
  line it writes shown as `Tool | ...`, and dev's Postgres line names the owner (`postgres`, password `levee`).
- **Every command finds the app from its solution:** `dev`, `diff`, `catalog`, `check` and each `generate` read the
  projects the app's solution lists, never every project under it; several Tools in it are refused when `dev` would run
  one ([the CLI](docs/reference/cli.md)).
- **`dotnet levee new` writes into a directory in use:** a repository with its README, `.git`, `.gitignore` (which gains
  the app's lines) and `nuget.config` (which gains the app's source beside its own) is written into; every file that
  collides is named and nothing is written ([the decision](docs/decisions/new-writes-into-a-repository.md)).
- **The scaffold pins `Microsoft.EntityFrameworkCore.Design`:** referenced by Adapters (`PrivateAssets="all"`) at the EF
  Core Levee is built on, so `dotnet ef migrations add` works as [Migrations](docs/postgres.md#migrations) writes it;
  the scaffold's Tool keeps its settings beside its build.

## Levee.Analyzers
- **LEVEE044's fix is `internal` in Composition:** the record it shows compiles where Composition's rules (LEVEE014) hold
  it; `public` in a Host with no Composition, for its tests.

## Docs
- **Where sign-in's pieces go beside Composition:** the `[SignedIn]` records, internal, with `AddLeveeOperations` and
  the policy in Composition; `AddLeveeIdentity` and the mapping in the Host ([Sign-in](docs/sign-in.md#you-write)).
- **The Tool's Development settings:** the web client's id, secret and redirects in the Tool's
  `appsettings.Development.json` ([Clients](docs/sign-in.md#clients)).
- **The sign-in code's email reaches its recipient:** the snippet passes the address to the mailer, marked `[Personal]`.
- **No password asked for, no hash stored:** the store's `PasswordHash` column is the same in every app, and null for an
  account made without one ([Sign-in](docs/sign-in.md#levee-decides)).
