---
status: held
release: 0.0.1-alpha.6.13
from: a consumer
---

# A fixture's database cloned from one migrated once

Held: each shared start runs the app's migrations on its own database
([a database per fixture](a-database-per-fixture-on-a-shared-server.md)); none is cloned from a template migrated
once (`create database … template …`).

**Why:** a clone copies what's in the database, not what's held on it: the database's own privileges (PUBLIC's
`temporary` revoked, `connect` granted to a role) and a role's settings in it (`alter role … in database …`), which
Levee's roles and an app's owner work both set, are on `pg_database` and `pg_db_role_setting`, and a clone has neither.
Its tests would run on a database laxer than production's, and pass where production refuses. Reopened if migrations
still dominate a suite once its containers are shared, with each clone given what its template held on it.
