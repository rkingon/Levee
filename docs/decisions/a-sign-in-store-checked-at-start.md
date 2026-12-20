---
status: built
release: 0.20.0
from: an audit
supersedes: start-refusals-of-one-cause-as-one-fix
---

# A Host refused on a sign-in store its Tool hasn't migrated

Built: a Host serving Levee.Identity checks, as it starts, that what the newest migration of each of sign-in's stores made
is in the database, read through the identity login from the catalog alone (that role never reads the migrations'
history), and refuses to start with `Fix:` run the Tool's `LeveeIdentitySetup.MigrateAsync` and grants when it isn't; a
store a later release migrated further passes. Where the identity login can't reach the database to check, the start is
refused saying so, apart from a missing migration. What the role may do with each table stays readiness's
(`SignInHealth`).

**Why:** core's own schema is refused at start, but a Host whose Tool skipped sign-in's migrations started and failed at
the first sign-in that needed them, or wherever an app mapped no readiness probe, never said why. Each check still names
one cause with one fix; folding those one upgrade answers stays held
([every start refusal a schema upgrade answers](every-start-refusal-a-schema-upgrade-answers-as-one-fix.md)).
