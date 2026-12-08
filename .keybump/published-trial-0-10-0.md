---
bump: patch
---

## Upgrading
- **An app scaffolded before answers a caller who isn't signed in 403 `access.unconfigured`** on its members'
  operations, where `new` now answers 401, and a member of another tenant `access.unconfigured`, where it now answers
  `access.denied`. To take the same: in the app's `AccessPolicy` (the Host's, or the Composition project's), after the
  member's grant, add `(var access, AnonymousPrincipal) => Error.Unauthenticated(...)` and
  `("member", Member) => Error.Forbidden("access.denied", ...)`, declare it (`[Refuses("access.denied",
  "access.unconfigured")]`), then `dotnet levee catalog --write`
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).

## Levee.Cli
- **`generate operation --result` takes C#'s keyword for a scalar** (`int`, `string?`, `IReadOnlyList<long>`,
  `IReadOnlyDictionary<string, decimal?>`), declaring nothing for it; a lowercase name that isn't one, a keyword given
  type arguments and a type nullable twice are refused.
- **`new`'s scaffold answers a caller who isn't signed in 401 on what needs one, and a member of another tenant 403
  `access.denied`**, its `AccessPolicyTests` holding both
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).
- **`new --web` installs the webs' packages before its build** where Node.js runs Vite and pnpm (or corepack) is there,
  as `dotnet levee dev` installs them, so the first build holds their scripts to the rules rather than warning they
  didn't run.
- **`new`'s next steps name `dotnet levee dev`** to run the app, with a web or without, not `dotnet run`.

## Docs
- **A release's site links main's files on GitHub at its own tag**, as its relative links already did: its quickstart's
  changelog, its roadmap's earlier releases.

## Repository
- **A trial runs in fresh `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH` and `DOTNET_CLI_HOME`** ([releasing](RELEASING.md)):
  the SDK's tool-resolver cache otherwise runs a local build of the version a published trial is of.
