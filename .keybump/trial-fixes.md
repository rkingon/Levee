---
bump: patch
---

## Levee.Identity
- **A sign-in code the hourly cap refused is logged at Warning**, naming the cap and never the address; the Code page
  states the cap to everyone, and still answers alike whether this address reached it.

## Levee.Cli
- **`dotnet levee dev` listens where the Host's launch profile says, https included**, the `Project` profile `dotnet
  watch` runs, every port of it kept from the app's Postgres; a port it picks is said as it's picked
  ([cli](docs/reference/cli.md)).
- **`dotnet levee dev` names its database** beside its server and roles, and says each project as its first build finishes
  it.
- **`dotnet levee generate operation` refuses a name the scaffold's build refuses** (CA1716: `me.who` would write a
  namespace `Me`), and writes nothing.
- **The scaffold's MCP server runs each call as its request's caller**, through the same `Authentication.Principal(user)`
  as `/ops`, where it ran every call as anonymous.
- **The scaffold logs EF's commands at Warning**, so a Host's log isn't its sweeps' SQL.
- **The scaffold's `AGENTS.md` and the brief point at `docs/Examples`**, never Levee's own test fixtures.

## Docs
- **[From the scaffold](docs/sign-in.md#from-the-scaffold):** moving a scaffolded app to Levee.Identity, step by step,
  each building; `levee new --sign-in` is held for 0.10.0.
