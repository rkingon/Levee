---
bump: patch
---

## Levee.Cli
- **`generate adapter`'s stand-in indents its members as the rest of the file does** (four spaces, no longer eight).

## Docs
- **From 0.19 to 0.20:** the Levee020 migration's file adds `using Levee.EntityFrameworkCore;`, which `dotnet ef` doesn't
  write ([deploying](docs/deploying.md#from-019-to-020)).
- **Quickstart:** the CLI installed in a tool manifest, beside `dnx`, and `--sign-in` in the flag table
  ([Quickstart](docs/quickstart.md)).
- **A web's client under `dotnet levee dev` on the app's own database:** the Tool run by hand with the web's URL dev lists,
  since `dev tool` runs against dev's database alone ([Clients](docs/sign-in.md#clients)).
- **An MCP listing refused:** any refusal under 500, `429 quota.exceeded` included, keeps its status as its JSON-RPC code,
  and a problem whose `kind` isn't Levee's reads as `platform.unreachable` ([MCP](docs/clients.md#mcp)).
- **`pwd+otp`** is the method the app's sign-in decision is asked with (`SignInAttempt.Method`), not an `amr` claim on the
  token ([sign-in](docs/sign-in.md#an-authenticator-app-as-the-second-factor)).
