---
status: built
release: 0.8.0
from: a trial
---

# Running the Tool by hand against dev's database meant guessing its owner's login

Built: `dotnet levee dev tool -- <args>` runs the app's Tool as `dev` runs it, against the database dev made, as its
owner with the Hosts' logins, in Development, from the Tool's own directory, and passes it what follows `--` as given: a
verb of the Tool's (registering a client, a seed of the developer's) with no setting typed. It refuses a database dev
hasn't made, set up, or granted to the roles the Hosts name, with `dotnet levee dev` as the fix, and an app whose
solution lists no Tool or several. `dev` names the owner too (`postgres`, password `levee`), in its Postgres line and in
[in development](../postgres.md#in-development). Under `dev`, the Tool runs from its directory, so its own
`appsettings.Development.json` is read, and each line it writes is shown; the scaffold's Tool keeps its settings beside
its build, so a deploy and a shell read them too.

**Why:** the trial registered a client by hand with six environment variables, the owner's name guessed from the
container. A verb of `dev`'s keeps one definition of how the Tool runs in development, the one provisioning uses. The
trial's Tool also read none of its settings under `dev` (its content root was the working directory) and said nothing,
so its web client was silently never registered.
