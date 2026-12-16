---
status: declined
release: 0.17.0
from: the maintainer
---

# Partition claims, feeds, quota charging, OAuth grants and dev tooling as modules

Declined for 0.17, each kept in core while the rest of what an app opts into became a module
([A module of Levee's own](../modules.md#a-module-of-levees-own)):

- **Partition claims:** part of the parents' SQL that moves a partition; split out, a module would own half a statement
  core runs.
- **Feeds:** declared per table in the app's own migrations, with no tables, options or Host side of their own, so a
  module would hold nothing but the reference.
- **Quota charging:** a guarantee the pipeline keeps around its cache fill and its writes, not a hook a module provides
  ([G5](../module-capabilities.md)); a plan supplies the limits from its own module
  ([a tenant's plan](a-tenants-plan-its-flags-its-limits-and-its-settings.md)).
- **OAuth grants:** mapped and sealed on the app's own rows and used as the vendor pipeline's credential, so moving them
  needs hooks into the app's model and a credential seam in Levee.Http that nothing else needs yet (G13, G20).
- **Dev tooling:** it observes every step of the pipeline; its closed lists stay closed, and a module reaches it through
  core's dev contracts where it needs to (G12).

**Why:** a module is worth its package where it owns tables, options or a Host side an app can leave out; each of these
is either a step of the pipeline every app runs or lives in the app's own rows and migrations. Decided again where one
grows a part an app could leave out.
