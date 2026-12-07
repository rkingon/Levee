---
status: built
release: 0.9.0
from: a trial
---

# `dotnet levee dev` makes the drains' role

In an app whose solution registers a drain (`AddLeveeEvents`), dev makes the drains' role the Hosts name
(`Postgres:Logins:drain:Username`, `drain` where none does), grants it `LeveeSchema.DrainGrants` after Levee's grants (or
checks the Tool's did), and gives each Host its login. A kept database whose drains are another role's is refused.

**Why:** it makes the other roles the Hosts name; a drain's role left to the developer meant extending the Tool by hand
to see product events locally.
