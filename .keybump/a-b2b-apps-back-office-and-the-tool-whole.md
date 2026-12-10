---
bump: patch
---

## Docs
- **[Sign-in](docs/sign-in.md#you-write):** the back office the Tool registers holds every word the top role grants
  beside its own (`PlatformAccess`), so it invites and grants an organization's first owner; a client limited to
  `platform-admin` is refused `access.beyond_issuer`
  ([Security](docs/security.md#the-platform-administers-an-organization) says which words a role takes).
- **[Postgres, the Tool whole](docs/postgres.md#the-tool-whole):** `OwnerWork.RunAsync` printed whole.
- **[Aggregates](docs/aggregates.md#you-write):** the repository's port, `ITeams`, declared before its adapter.
- **[Deploying](docs/deploying.md#every-replica):** a signed-in web's session cookie is about 10 KB, past a proxy's
  default 8 KB header limit; nginx's settings to raise.
- **[Webs, the dev loop](docs/web.md#the-dev-loop):** a new fragment's route is mapped as the web starts, so it needs a
  restart.
- **Held:** a new fragment routed without a restart, a person signed in from the command line in development on
  Levee.Identity, a `Guid` scope key from `generate operation`, and a slimmer session cookie.

## Repository
- **A docs snippet may hold others,** its copy leaving their markers out, so a method is shown whole and its steps apart.
