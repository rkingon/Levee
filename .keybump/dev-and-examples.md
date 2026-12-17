---
bump: patch
---

## Levee.Cli
- **`dotnet levee dev` builds a test project an import makes another role:** a project whose own file sets a test's
  `LeveeRole` is left out of dev's first build only where MSBuild evaluates it as one still, after what it imports and
  under the properties the solution's build gives it, the configuration and platform the solution maps it to among
  them; one a `Directory.Build.targets`, an import after its role or a targets path it names makes another role, that
  MSBuild can't evaluate, whose configuration in the solution dev can't read (a `.slnx` that maps it, or an environment
  naming two in two spellings), or that the solution's whole configuration MSBuild writes changes, is built, where
  0.17.1 left it out as its file read. What dev runs is still what each project's own file names.
- **dev reads an environment in any spelling of its name:** `DOTNET_environment` or `aspnetcore_environment`, inherited
  or in a launch profile, is read as the host's configuration reads it, where 0.17.1 took the process as running in
  Development and gave it the database, the collector's credential and the providers' stand-ins; two spellings in one
  launch profile no longer fail reading its settings. A variable dev sets for a process (the Tool's
  `DOTNET_ENVIRONMENT=Development` among them) replaces every other spelling of it the process would inherit.
- **The scaffold's `Authentication` summary says what it registers:** outside Development no scheme until the app's own
  (`JwtBearer`) is added, so every caller there is anonymous; it said the app's own ran everywhere else.
- **`generate adapter` says it wrote the address placeholder only where it did:** a preview says `--write` writes it,
  `--write` that it's written, and a run that finds it there that the Host's settings hold it; with several Hosts, or a
  Host whose settings already name the vendor otherwise, nothing is written and nothing is said to be.

## Docs
- **The Drive consent examples escape the tenant:** the Host's form action and the Host's and web's return address put
  the tenant back as the one segment it came in as (`a%23b`, never `a#b`, which the browser reads as a fragment), in
  [connections](docs/connections.md) and [rules](docs/rules.md).
