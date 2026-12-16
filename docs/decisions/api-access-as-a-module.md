---
status: built
release: 0.17.0
from: the maintainer
---

# API keys, registered clients and credential leads as a module of Levee's own

Built ([A module of Levee's own](../modules.md#a-module-of-levees-own)): API access is the module `Levee.ApiAccess`
(`api_access`), composed by one reference from the Adapter project that declares the app's context. Its tables keep their
names (`levee_api_key`, `levee_registered_client`, `levee_credential_lead`) and their rows: its install is the SQL core's
upgrade ran until 0.17.0, so it takes over an earlier installation, keys under `lvk_` and clients under `lvs_` included.
Its key scheme is its Host side, `Levee.ApiAccess.Host`, which a Host activates with `AddLeveeApiKeys()` on its
authentication; `LeveeApiKeys` keeps its namespace. What an app's code names stays in `Levee` (`IApiKeys`,
`IRegisteredClients`, `CredentialLeads`, `IAccessLimitedPrincipal`), and so do a credential's limits, which the pipeline
holds whatever issued it.

- **One lock order for every owner's step:** the leads' lock, database-wide, first (core's upgrade, `LeveeSchema.Modules`,
  the leads' write, the owner's adoption of a client), then the modules' lock, then any DDL. Each install is one statement,
  so it holds its locks to its end and leaves nothing behind when it's refused, in a migration's script, `psql` or a command.
- **An app's migration from before the module keeps working:** `LeveeSchema.CredentialLeads` stays in
  `Levee.EntityFrameworkCore`, with the SQL it needs, and installs API access first wherever it isn't at its package's
  release (refused where a newer release installed it); at that release it's the leads' write alone.
- **Leads are API access's, every kind:** a Host on Postgres declaring any (a third party's clients' included) without
  composing it doesn't start, since the database adoption reads them from is the module's.
- **The leads are written after the modules:** the scaffold's Tool and `LeveePostgresOptions.CredentialLeads` run after
  `Modules`, before the grants; `dotnet levee new --api-access` writes the app this way, and without it composes none.
- **Start checks are the module's** (`IModuleCheck`): its functions granted, then its leads compared, read only where the
  role may.
- **LEVEE196** holds a Host side activated on `AuthenticationBuilder` with no endpoint to its activation, and takes a
  generic mapping (`MapLeveeWebhook<TSource>`) as one.

Not taken:
- **The leads option as the module's** (`o.CredentialLeads` an extension of `Levee.ApiAccess`): a third party's clients'
  lead is Levee.Identity's to read, and core checks the kinds a Host reads against them; the start refuses leads declared
  without the module instead.
- **A module per kind:** a lead change scans keys and clients together, under one lock; split, two modules would each
  need the other's tables.
- **The SQL moved out of `Levee.EntityFrameworkCore`:** `LeveeSchema.CredentialLeads` is a member an app's migration
  calls, and a member can't move to another assembly.
- **Core's leads lock dropped from its upgrade:** every owner's step takes it first, so none holds DDL while it waits for
  another schema's write of its leads.
- **The scaffold activating the key scheme:** a Host taking keys needs a `[SignedIn(Caller.Client)]` caller of the app's
  own, which the scaffold doesn't write.

**Why:** an app that issues no credentials got their tables, functions and start checks from core all the same. As a
module they come where the app composes it, and an app's existing keys, clients and migrations keep working.
