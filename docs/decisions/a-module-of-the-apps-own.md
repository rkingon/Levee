---
status: open
release: next
from: the maintainer
---

# A module of the app's own: its operations, tables, grants, checks and shape, composed as one

Open, slotted into [0.14.0](../roadmap.md#0140): a part of an app (billing, onboarding, a tenant's settings) built as a
module of its own projects, composed into the app by one conventional call, keeping every guarantee Levee gives the
app's own code, so what Levee doesn't first-party an app builds without waiting for it.

What already holds, so isn't this decision's: a Composition composes operations from several Contracts and Application
projects into one catalog, and `AddLeveePart` adds a part beside it; Levee's rules judge a module's projects as they do
the app's, each project under its role (LEVEE001); its ports and adapters bind as any app's; an `IAdmission` of the
module's is asked beside the app's, every one in turn; access words several Contracts projects share are described once
(LEVEE154).

What's missing, and this decision opens:
- **Its access policy's grants:** an app has one `IAccessPolicy`, so a module can't say what its operations need; the
  app rewrites its policy for each module. A module's grants composed into the app's policy, the app still deciding.
- **Its tables:** the product's data is one context (`AddLeveePostgres<TContext>`; another beside it is refused, a
  library's own store apart, [Postgres](../postgres.md)), so a module's tables are the app's context's, configured and
  migrated by hand, their isolation written in the app's migrations. A module's model and isolation declared beside it,
  applied by the app's context and its migrations in one conventional step.
- **Its start checks:** `IStartCheck` and the startup check's message are internal, so a module can't refuse a
  misconfigured Host in Levee's voice. A narrow public contract for a module's check.
- **Its shape for agents:** `[Brief]` is internal and `levee brief` reads Levee's own packages, so an agent working in
  the app never sees a module's conventional shape. A module's brief entries, read beside Levee's.
- **The call that composes it:** one conventional entry point a module ships (its operations, adapters, policy grants,
  model, checks), so composing one is a line, written the same way in every app.

Not yet: a module in a package of its own repository (third parties, Levee's own deeper areas such as a tenant's
settings or single sign-on a tenant brings). It needs what this decision opens plus a contract stable across Levee's
versions, so it waits for a module of the app's own to show what that contract is. Built against a real module, so each
contract opened is one a module needed.

**Why:** where Levee didn't reach, a consumer waited for a release (verified addresses, a sign-in hint, a Tool's
persona), or wrote around it. A module built from Levee's own primitives holds Levee's guarantees, so the way not to get
stuck is a module's conventional shape, not a hook into the pipeline that every guarantee would have to trust.
