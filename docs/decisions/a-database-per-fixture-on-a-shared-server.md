---
status: built
release: 0.0.1-alpha.6.13
from: a consumer
---

# A fixture's database on a server the run shares, not a container of its own

Built: `LeveePostgresOptions.Shared`. A start with it gets a database of its own, named by Levee.Testing (`levee_<n>`,
never reused in a process) and set up as every start is, on a container the run's other shared starts of the same image
share; disposing it drops the database and leaves the container for the next. A container takes one setup at a time,
and a start that finds none free starts another, so fixtures starting together still start together; containers stay
up for the run. Off by default: a start without it has a container of its own, as before. `Database` named with
`Shared` is refused, before any container starts.

**Why:** a consumer composed its Host a dozen ways (one module off in each), each with its own worker on Oxbow's queue,
so each needed a database of its own: a tenant apart wouldn't do, since one Host's worker would take another's jobs.
Each fixture started a container, made its TLS and ran every migration, and the suite spent most of its time there. The
alternative it named, a Testcontainers fixture of its own, is the copy that drifts
([the scaffold's pipeline test](scaffold-pipeline-test-on-levee-testing.md)). One setup at a time on a server because
roles are the server's: Levee's role SQL and an app's migrations write them, and two at once on one role collide. Opt-in
because what a start does to a role (made, granted a role, its settings, and Levee's grants taking back what it held on
any database but connecting) every database on that server sees, and a database made from `template1` lacks what an
image installs only into its own: a fixture that needs its roles or its image's database to itself leaves it off.
