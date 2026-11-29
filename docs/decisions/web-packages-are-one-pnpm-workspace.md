---
status: built
release: 0.0.1-alpha.6
from: the maintainer
---

# A web's packages installed by pnpm, one workspace per app

Built: Levee scaffolds and defaults to pnpm. An app's webs are one pnpm workspace: `pnpm-workspace.yaml` at the app's
root lists each web's `ui/`, the root's `package.json` pins pnpm (`packageManager`) so corepack runs that one, and one
`pnpm-lock.yaml` at the root is every web's. `generate web` and `new --web` write and extend it. The host, `dotnet levee
dev` and the publish target install with the manager the nearest lockfile names, from the web's `ui/` up to the app's
root: npm's and yarn's lockfiles keep their managers, and with none it's pnpm. pnpm missing, with no corepack to provide
it, is refused with its `Fix:`.

**Why:** an app with several webs installs the same packages for each; one workspace is one install, one lockfile to
review and one store, where npm's per-web installs were a lockfile and a `node_modules` each. pnpm's layout links only
what a package declares, so a web can't import what it doesn't list. Following the lockfile rather than requiring pnpm
keeps an app that chose npm or yarn working.
