# Security

<!-- guide: stub -->

## Levee decides

Levee's guarantees are against mistakes: code that compiles in the wrong shape, and writes the contract didn't declare. Authorization is decided once, isolation is the database's, and every write is audited in its own transaction,
redacted, append-only.

## You write

To be written: `[Secret]` and `[Personal]` on what an operation takes, `IAccessPolicy` and `IAdmission`, the runtime role
as `LeveeSchema.Grants(role)` gives it ([Postgres & RLS](postgres.md#the-runtime-role)).

## What holds it

- **The build** refuses every way it knows for code of the app's to step around the pipeline: committing, opening a
  connection of its own, setting the scope settings, service location, I/O in the core, calling the application from a
  Host. Each is a rule with a test that proves it fires. Turning the rules off is itself refused (LEVEE006, LEVEE009): by
  property, by config severity or a global config's `build_property.Levee*`, by a generated-file header, or by a Test role
  on a project with no test framework. A project that references a test framework and calls itself a test is believed.
- **At run time,** what the build can't see is held anyway: the app's context refuses any command outside a transaction
  the unit of work began (a seeder, a resolved context, a hosted loop, EF's own `SaveChanges` transaction); a second
  context, registered by its options, as itself or behind an interface, fails the host's start, as does a context the
  guard can't reach (configured in `OnConfiguring`); a table the context maps without a row-level security policy fails
  before the first operation; an undeclared write fails in a read-only transaction; a write
  outside the operation's scope fails row-level security; and the runtime role adds to the audit only through
  `levee_audit_write`, which stamps its own time, so it can't change, remove or backdate a record.
- **Not covered:** hostile code running as the app's role. The scope is a transaction setting the unit of work sets, and
  `levee_audit_write` is callable by that role: code that sets the one or calls the other anyway (by reflection, a raw
  connection, or SQL the build can't see) moves into another tenant's rows or adds a misleading record. The build refuses
  every such spelling it knows, but no analyzer of a general-purpose language sees them all. A dependency the app trusts is
  trusted. Separating that is the database's roles, per tenant or per service, not Levee's.
- **A surface of the app's own** that picks an operation by a name it was handed (a `switch` over strings, a dictionary
  of factories) is a second catalog: ordinary code to the build, so not refused. Every operation it sends still runs the
  pipeline (access, scope, audit), but its names, schemas and refusals are its own, not the catalog's.
  `MapLeveeOperations` and `WithLeveeOperations` are the surfaces; a hand-written one is a miss.
- **What a save wrote, as EF tells it:** an aggregate's history names the roots the unit of work's saves wrote through
  EF, as ABP's entity history and Hibernate Envers name what their ORM's save wrote. A save callback or interceptor that
  stops EF's account and the database's agreeing (suppressing the save, accepting its changes itself, clearing the change
  tracker) or a session's `search_path` changed mid-operation isn't covered, any more than hostile code is; nor are raw
  SQL and set-based writes of a root's table, which run past the unit of work. The ordinary shapes are refused instead: a
  callback that tracks or moves a root or a child once the save writes, a save interceptor registered after Levee's, a
  flush inside a save, and a set-based write of a child table.
- **SQL of the app's own that runs as someone else:** a `security definer` function a migration creates runs with its
  owner's rights, which row-level security may not bind. Levee's own (`levee_audit_write`) is held by the audit's insert
  policies when the schema's owner is an ordinary role (no superuser, not bypassing row-level security), since no policy
  binds one that is; an app's is the app's to answer for, as any grant of its own is.

## Your choice

To be written: who may do what (`IAccessPolicy`), who the caller is (the Host's), and what's personal (`[Personal]`).

## Not here

To be written.
